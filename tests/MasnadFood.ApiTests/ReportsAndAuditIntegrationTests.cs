using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class ReportsAndAuditIntegrationTests
{
    private const string StrongPassword = "StrongPass!2026";

    private static async Task<string> LoginTokenAsync(HttpClient client, string userName, string password)
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(userName, password),
            ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default))!.AccessToken;
    }

    private static async Task<HttpResponseMessage> SendWithBearerAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string token,
        object? jsonBody = null)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (jsonBody is not null)
        {
            req.Content = JsonContent.Create(jsonBody, options: ContractJsonSerializerOptions.Default);
        }

        return await client.SendAsync(req);
    }

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ContractJsonSerializerOptions.Default);
        Assert.NotNull(problem);
        return problem;
    }

    private static async Task<(FoodCategory Cat, FoodItem WithinItem, FoodItem ExcessItem)> SeedMenuAsync(
        MasnadFoodApiFactory factory,
        SqlServerAuthTestHelper dbHelper)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var cat = new FoodCategory { Name = $"RepCat_{suffix}", IsActive = true };
        db.FoodCategories.Add(cat);
        await db.SaveChangesAsync();
        dbHelper.TrackCategory(cat.Id);

        var withinItem = new FoodItem
        {
            FoodCategoryId = cat.Id,
            Name = $"شاورما_{suffix}",
            Unit = "سندوتش",
            Price = 4000m,
            IsAvailable = true,
            IsArchived = false
        };
        var excessItem = new FoodItem
        {
            FoodCategoryId = cat.Id,
            Name = $"مندي_لحم_{suffix}",
            Unit = "نفر",
            Price = 5400m,
            IsAvailable = true,
            IsArchived = false
        };

        db.FoodItems.AddRange(withinItem, excessItem);
        await db.SaveChangesAsync();
        dbHelper.TrackItem(withinItem.Id);
        dbHelper.TrackItem(excessItem.Id);

        return (cat, withinItem, excessItem);
    }

    private static async Task<DailySession> CreateSessionWithParticipantsAsync(
        MasnadFoodApiFactory factory,
        SqlServerAuthTestHelper dbHelper,
        DateOnly businessDate,
        DailySessionStatus status,
        params ApplicationUser[] participants)
    {
        var session = await dbHelper.CreateTestDailySessionAsync(
            businessDate,
            status,
            new TimeOnly(8, 0),
            new TimeOnly(10, 50),
            s =>
            {
                s.RestaurantName = "مطعم الشيباني";
                s.OpenedAtUtc = DateTime.UtcNow.AddHours(-2);
                if (status is DailySessionStatus.Closed or DailySessionStatus.Exported or DailySessionStatus.Completed)
                {
                    s.ClosedAtUtc = DateTime.UtcNow.AddMinutes(-30);
                }
            });

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var p in participants)
        {
            db.DailyParticipants.Add(new DailyParticipant
            {
                DailySessionId = session.Id,
                UserId = p.Id,
                EmployeeFullNameSnapshot = p.FullName
            });
        }

        await db.SaveChangesAsync();
        return session;
    }

    private static async Task<OrderDetailDto> SubmitOrderAsync(
        HttpClient client,
        SqlServerAuthTestHelper dbHelper,
        string userToken,
        FoodItem item,
        int quantity = 1)
    {
        var putRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            userToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(item.Id, quantity, item.Price)], null));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var draft = (await putRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        var subRes = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/orders/my-today/submit",
            userToken,
            new SubmitMyTodayOrderRequestDto(draft.RowVersion));
        Assert.Equal(HttpStatusCode.OK, subRes.StatusCode);
        return (await subRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
    }

    private static async Task<OrderDetailDto> ApproveOrderAsync(
        HttpClient client,
        string adminToken,
        OrderDetailDto pendingOrder,
        string? note = null)
    {
        var res = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/approvals/{pendingOrder.Id}/approve",
            adminToken,
            new OrderApprovalDecisionRequestDto(pendingOrder.OrderRevision, note, pendingOrder.RowVersion));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
    }

    [Fact]
    public async Task ReportsAndAuditEndpoints_EnforceAuthAdminRoleAndValidation()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = await dbHelper.CreateTestUserAsync($"rep_adm_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin);
        var mustChangeAdmin = await dbHelper.CreateTestUserAsync($"rep_mca_{suffix}", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"rep_emp_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var mustChangeToken = await LoginTokenAsync(client, mustChangeAdmin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        string[] adminOnlyPaths =
        [
            "/api/v1/reports/daily-financial?businessDate=2026-12-10",
            "/api/v1/reports/period-financial?fromDate=2026-12-01&toDate=2026-12-10",
            "/api/v1/reports/employee-participation?fromDate=2026-12-01&toDate=2026-12-10",
            "/api/v1/audit-logs"
        ];

        foreach (var path in adminOnlyPaths)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, path, empToken)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, path, mustChangeToken)).StatusCode);
        }

        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial", adminToken))).ErrorCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-02-30", adminToken))).ErrorCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/period-financial?fromDate=2026-12-10&toDate=2026-12-01", adminToken))).ErrorCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/period-financial?fromDate=2025-01-01&toDate=2026-12-31", adminToken))).ErrorCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/audit-logs?fromUtc=2026-12-10T10:00:00Z&toUtc=2026-12-09T10:00:00Z", adminToken))).ErrorCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/audit-logs?pageSize=101", adminToken))).ErrorCode);

        var missingRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-25", adminToken);
        Assert.Equal(HttpStatusCode.OK, missingRes.StatusCode);
        var missingReport = await missingRes.Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(missingReport);
        Assert.False(missingReport.SessionExists);
        Assert.Equal(FinancialCompletenessStatus.MissingSession, missingReport.FinancialCompletenessStatus);
        Assert.Empty(missingReport.Orders);
    }

    [Fact]
    public async Task DailyFinancialReport_FullLifecycleSnapshotsSelfApprovalReversalsAndDeliveryFee_ReconcilesAccurately()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 11, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var (_, _, excessItem) = await SeedMenuAsync(factory, dbHelper);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var admin = await dbHelper.CreateTestUserAsync($"dr_adm_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin);
        var empPaid = await dbHelper.CreateTestUserAsync($"dr_e1_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var empPending = await dbHelper.CreateTestUserAsync($"dr_e2_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var empNoOrder = await dbHelper.CreateTestUserAsync($"dr_e3_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        var session = await CreateSessionWithParticipantsAsync(
            factory, dbHelper, new DateOnly(2026, 12, 11), DailySessionStatus.Open, admin, empPaid, empPending, empNoOrder);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empPaidToken = await LoginTokenAsync(client, empPaid.UserName!, StrongPassword);
        var empPendingToken = await LoginTokenAsync(client, empPending.UserName!, StrongPassword);

        var openReport = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-11", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.SessionNotClosed, openReport!.FinancialCompletenessStatus);

        var adminSubmit = await SubmitOrderAsync(client, dbHelper, adminToken, excessItem);
        var paidSubmit = await SubmitOrderAsync(client, dbHelper, empPaidToken, excessItem);
        var pendingSubmit = await SubmitOrderAsync(client, dbHelper, empPendingToken, excessItem);

        var latestAdminOrder = await ApproveOrderAsync(client, adminToken, adminSubmit, "self-ok");
        var latestPaidOrder = await ApproveOrderAsync(client, adminToken, paidSubmit, "ok");

        // Mutate menu item price after confirmation; confirmed order snapshots must stay 5400m each
        var itemDto = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{excessItem.Id}", adminToken))
            .Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default);
        await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{excessItem.Id}/price", adminToken, new UpdateFoodItemPriceRequestDto(5900m, itemDto!.RowVersion));

        // Close session past cutoff (11:00 Asia/Aden = 08:00Z)
        time.SetUtcNow(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var lifecycle = scope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();
            await lifecycle.CloseTodaySessionAsync();
        }

        // PendingApprovals with ProjectedPending*
        var pendingReport = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-11", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.PendingApprovals, pendingReport!.FinancialCompletenessStatus);
        Assert.Equal(10800m, pendingReport.TotalMealCost); // 5400 * 2 snapshot
        Assert.Equal(5400m, pendingReport.ProjectedPendingMealCost);
        Assert.Equal(400m, pendingReport.ProjectedPendingExcess);
        Assert.Equal(1, pendingReport.SelfApprovedOrdersCount);
        Assert.Equal(400m, pendingReport.SelfApprovedExcessTotal);

        // Reject pending -> AwaitingCollectionAndDelivery
        var rejRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/approvals/{pendingSubmit.Id}/reject", adminToken,
            new OrderApprovalDecisionRequestDto(pendingSubmit.OrderRevision, "too high", pendingSubmit.RowVersion));
        Assert.Equal(HttpStatusCode.OK, rejRes.StatusCode);

        var awaitingBoth = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-11", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.AwaitingCollectionAndDelivery, awaitingBoth!.FinancialCompletenessStatus);
        Assert.Equal(2, awaitingBoth.EmployeesWithOutstandingExcessCount);
        Assert.Equal(0m, awaitingBoth.ProjectedPendingMealCost);

        // Collect Admin & EmpPaid -> reverse EmpPaid -> verify outstanding -> recollect EmpPaid
        var colAdminRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{adminSubmit.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), latestAdminOrder.OrderRevision, latestAdminOrder.RowVersion, "paid"));
        Assert.Equal(HttpStatusCode.OK, colAdminRes.StatusCode);

        var colPaidRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{paidSubmit.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), latestPaidOrder.OrderRevision, latestPaidOrder.RowVersion, "paid"));
        Assert.Equal(HttpStatusCode.OK, colPaidRes.StatusCode);
        var colPaid = await colPaidRes.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default);

        var revRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{colPaid!.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "mistake"));
        Assert.Equal(HttpStatusCode.OK, revRes.StatusCode);

        var afterRevReport = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-11", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(400m, afterRevReport!.TotalCollectedExcess);
        Assert.Equal(400m, afterRevReport.TotalOutstandingExcess);
        Assert.Equal(1, afterRevReport.EmployeesWithOutstandingExcessCount);

        var paidLatest = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{paidSubmit.Id}", adminToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{paidSubmit.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), paidLatest!.OrderRevision, paidLatest.RowVersion, "recollect"))).StatusCode);

        // Export -> AwaitingDeliveryFee
        var sessDetail = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);
        var exportRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken,
            new ConcurrencyCommandDto(sessDetail!.RowVersion));
        Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
        var exportedDetail = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);

        var awaitingDelivery = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-11", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.AwaitingDeliveryFee, awaitingDelivery!.FinancialCompletenessStatus);
        Assert.Null(awaitingDelivery.CompanyTotalCost);

        // Complete with DeliveryFee = 1500m -> Complete
        var compRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1500m, exportedDetail!.RowVersion));
        Assert.Equal(HttpStatusCode.OK, compRes.StatusCode);

        var finalReport = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-11", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.Complete, finalReport!.FinancialCompletenessStatus);
        Assert.Equal(DailySessionStatus.Completed, finalReport.SessionStatus);
        Assert.Equal(4, finalReport.EligibleEmployeesCount);
        Assert.Equal(2, finalReport.ConfirmedOrdersCount);
        Assert.Equal(2, finalReport.EmployeesWithoutConfirmedOrderCount);
        Assert.Equal(10800m, finalReport.TotalMealCost);
        Assert.Equal(10000m, finalReport.TotalCompanyFoodShare);
        Assert.Equal(800m, finalReport.TotalEmployeeExcess);
        Assert.Equal(800m, finalReport.TotalCollectedExcess);
        Assert.Equal(0m, finalReport.TotalOutstandingExcess);
        Assert.Equal(1500m, finalReport.DeliveryFee);
        Assert.Equal(11500m, finalReport.CompanyTotalCost);
        Assert.Equal(12300m, finalReport.GrandTotal);
        Assert.Equal(0, finalReport.EmployeesWithOutstandingExcessCount);
        Assert.Equal(1, finalReport.SelfApprovedOrdersCount);
        Assert.Equal(400m, finalReport.SelfApprovedExcessTotal);
    }

    [Fact]
    public async Task PeriodParticipationAndAuditLogs_EndToEndQueriesFiltersDeduplicationAndSecretRedaction()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 12, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var (_, withinItem, excessItem) = await SeedMenuAsync(factory, dbHelper);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var admin = await dbHelper.CreateTestUserAsync($"pp_adm_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"pp_emp_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        // Day 1 (2026-12-12): emp places unpaid excess (5400 = 5000 + 400); Closed
        var d1 = new DateOnly(2026, 12, 12);
        var s1 = await CreateSessionWithParticipantsAsync(factory, dbHelper, d1, DailySessionStatus.Open, admin, emp);
        var d1Order = await SubmitOrderAsync(client, dbHelper, empToken, excessItem);
        _ = await ApproveOrderAsync(client, adminToken, d1Order, "ok d1");

        time.SetUtcNow(new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero));
        await using (var scope1 = factory.Services.CreateAsyncScope())
        {
            await scope1.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync();
        }

        // Day 2 (2026-12-13): Zero-Order Completed session (advance clock past Day 2 cutoff & refresh token)
        var d2 = new DateOnly(2026, 12, 13);
        time.SetUtcNow(new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero));
        adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var s2 = await CreateSessionWithParticipantsAsync(factory, dbHelper, d2, DailySessionStatus.Closed, admin, emp);
        var s2Detail = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{s2.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s2.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.ZeroOrder, null, null, 0m, s2Detail!.RowVersion))).StatusCode);

        // Day 3 (2026-12-14): emp places second unpaid excess (400), admin places within-budget (4000)
        var d3 = new DateOnly(2026, 12, 14);
        time.SetUtcNow(new DateTimeOffset(2026, 12, 14, 6, 0, 0, TimeSpan.Zero));
        adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);
        _ = await CreateSessionWithParticipantsAsync(factory, dbHelper, d3, DailySessionStatus.Open, admin, emp);
        var d3Order = await SubmitOrderAsync(client, dbHelper, empToken, excessItem);
        _ = await ApproveOrderAsync(client, adminToken, d3Order, "ok d3");
        _ = await SubmitOrderAsync(client, dbHelper, adminToken, withinItem);

        time.SetUtcNow(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        await using (var scope3 = factory.Services.CreateAsyncScope())
        {
            await scope3.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync();
        }

        // Deactivate emp after Day 3; participation report MUST keep historical rows and reflect IsActive = false
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/employees/{emp.Id}/status", adminToken,
            new SetEmployeeStatusRequestDto(false))).StatusCode);

        var weekReport = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/period-financial?fromDate=2026-12-12&toDate=2026-12-18", adminToken))
            .Content.ReadFromJsonAsync<PeriodFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(7, weekReport!.DailyBreakdown.Count);
        Assert.Equal(3, weekReport.SessionsCount);
        Assert.Equal(1, weekReport.ZeroOrderCompletedSessionsCount);
        Assert.Equal(4, weekReport.MissingSessionsCount);
        Assert.Equal(3, weekReport.ConfirmedOrdersCount);
        Assert.Equal(14800m, weekReport.TotalMealCost); // 5400 + 5400 + 4000
        Assert.Equal(14000m, weekReport.TotalCompanyFoodShare); // 5000 + 5000 + 4000
        Assert.Equal(800m, weekReport.TotalEmployeeExcess);
        Assert.Equal(0m, weekReport.TotalCollectedExcess);
        Assert.Equal(800m, weekReport.TotalOutstandingExcess);
        Assert.Equal(0m, weekReport.KnownDeliveryFees);
        Assert.Equal(2, weekReport.SessionsWithUnknownDeliveryFeeCount);
        Assert.Null(weekReport.CompanyTotalCost);
        Assert.Null(weekReport.GrandTotal);
        Assert.Equal(1, weekReport.EmployeesWithOutstandingExcessCount);

        var partAll = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/employee-participation?fromDate=2026-12-12&toDate=2026-12-14&page=1&pageSize=10", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<EmployeeParticipationReportItemDto>>(ContractJsonSerializerOptions.Default);
        Assert.Equal(2, partAll!.TotalCount);
        var empItem = Assert.Single(partAll.Items, i => i.UserId == emp.Id);
        Assert.False(empItem.IsActive);
        Assert.Equal(3, empItem.ParticipatedSessionsCount);
        Assert.Equal(2, empItem.ConfirmedOrdersCount);
        Assert.Equal(10800m, empItem.TotalMealCost);
        Assert.Equal(800m, empItem.TotalOutstandingExcess);

        var onlyDebt = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/employee-participation?fromDate=2026-12-12&toDate=2026-12-14&hasOutstandingExcessOnly=true", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<EmployeeParticipationReportItemDto>>(ContractJsonSerializerOptions.Default);
        Assert.Equal(emp.Id, Assert.Single(onlyDebt!.Items).UserId);

        var filteredUser = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/reports/employee-participation?fromDate=2026-12-12&toDate=2026-12-14&userId={admin.Id}", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<EmployeeParticipationReportItemDto>>(ContractJsonSerializerOptions.Default);
        Assert.Equal(admin.Id, Assert.Single(filteredUser!.Items).UserId);

        // Audit logs HTTP queries + System event + read-only defensive redaction check
        await using var auditScope = factory.Services.CreateAsyncScope();
        var db = auditScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var secretEntityId = $"secret-test-{suffix}";
        var injectedAudit = AuditLog.ForSystem(
            "SensitiveProbeAction",
            "SecurityProbe",
            secretEntityId,
            new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc),
            newValuesJson: """{"userName":"probe","passwordHash":"MUST_NOT_LEAK","signingKey":"TOP_SECRET","exportContentHash":"sha256:keepme"}""");
        db.AuditLogs.Add(injectedAudit);
        await db.SaveChangesAsync();

        try
        {
            var probeRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/audit-logs?actorType=System&action=SensitiveProbeAction&entityType=SecurityProbe&entityId={secretEntityId}", adminToken);
            Assert.Equal(HttpStatusCode.OK, probeRes.StatusCode);
            var probePage = await probeRes.Content.ReadFromJsonAsync<PagedResponseDto<AuditLogDto>>(ContractJsonSerializerOptions.Default);
            var entry = Assert.Single(probePage!.Items);
            Assert.Null(entry.ActorFullName);
            Assert.NotNull(entry.NewValuesJson);
            Assert.DoesNotContain("MUST_NOT_LEAK", entry.NewValuesJson);
            Assert.DoesNotContain("TOP_SECRET", entry.NewValuesJson);
            Assert.Contains("[REDACTED]", entry.NewValuesJson);
            Assert.Contains("sha256:keepme", entry.NewValuesJson);

            var rawStored = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.Id == injectedAudit.Id);
            Assert.Contains("MUST_NOT_LEAK", rawStored.NewValuesJson);

            var userLogs = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/audit-logs?actorUserId={admin.Id}&actorType=User&page=1&pageSize=2", adminToken))
                .Content.ReadFromJsonAsync<PagedResponseDto<AuditLogDto>>(ContractJsonSerializerOptions.Default);
            Assert.Equal(2, userLogs!.Items.Count);
            Assert.True(userLogs.TotalCount >= 2);
            Assert.True(userLogs.Items[0].OccurredAtUtc > userLogs.Items[1].OccurredAtUtc
                || (userLogs.Items[0].OccurredAtUtc == userLogs.Items[1].OccurredAtUtc && userLogs.Items[0].Id > userLogs.Items[1].Id));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM [AuditLogs] WHERE [Id] = {0};", injectedAudit.Id);
        }
    }

    [Fact]
    public async Task ConcurrentReportVsCollectionReversalAndCompletion_NeverObservesTornFinancialState()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 15, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var (_, _, excessItem) = await SeedMenuAsync(factory, dbHelper);
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var admin = await dbHelper.CreateTestUserAsync($"cr_adm_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"cr_emp_{suffix}", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2026, 12, 15), DailySessionStatus.Open, admin, emp);
        var order = await SubmitOrderAsync(client, dbHelper, empToken, excessItem);
        var approved = await ApproveOrderAsync(client, adminToken, order, "ok");

        time.SetUtcNow(new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync();
        }

        var sessDetail = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);
        var exportRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken,
            new ConcurrencyCommandDto(sessDetail!.RowVersion));
        Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
        var exported = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);

        var stopPolling = false;
        var readerTasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            using var readerClient = factory.CreateClient();
            while (!Volatile.Read(ref stopPolling))
            {
                var dailyRes = await SendWithBearerAsync(readerClient, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2026-12-15", adminToken);
                Assert.Equal(HttpStatusCode.OK, dailyRes.StatusCode);
                var daily = await dailyRes.Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
                Assert.Equal(5400m, daily!.TotalMealCost);
                Assert.Equal(5000m, daily.TotalCompanyFoodShare);
                Assert.Equal(400m, daily.TotalEmployeeExcess);
                Assert.Equal(daily.TotalEmployeeExcess, daily.TotalCollectedExcess + daily.TotalOutstandingExcess);
                if (daily.FinancialCompletenessStatus == FinancialCompletenessStatus.Complete)
                {
                    Assert.Equal(0m, daily.TotalOutstandingExcess);
                    Assert.NotNull(daily.DeliveryFee);
                    Assert.NotNull(daily.GrandTotal);
                }
            }
        }).ToArray();

        var col1 = await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{order.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, approved.RowVersion, "c1")))
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{col1!.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "r1"))).StatusCode);

        var latestOrder = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{order.Id}", adminToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{order.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), latestOrder!.OrderRevision, latestOrder.RowVersion, "c2"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 750m, exported!.RowVersion))).StatusCode);

        Volatile.Write(ref stopPolling, true);
        await Task.WhenAll(readerTasks);
    }
}

using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.BackgroundJobs;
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
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;
using Xunit.Abstractions;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class FinalBackendReadinessTests(ITestOutputHelper output)
{
    private const string StrongPassword = "StrongPass!2026";
    private const string NewStrongPassword = "UpdatedPass!2027";

    private static async Task<LoginResponseDto> LoginAsync(HttpClient client, string userName, string password)
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(userName, password),
            ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default))!;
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
        return JsonSerializer.Deserialize<ApiProblemDetails>(raw, ContractJsonSerializerOptions.Default)!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Timed out waiting for hosted scheduler condition.");
            }

            await Task.Delay(15);
        }
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0d;
        var idx = Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1);
        return sorted[idx];
    }

    [Fact]
    public async Task EndToEnd_33StepCompleteBusinessScenario_ReconcilesAllTotalsPdfAndAuditTrail()
    {
        // 07:59:30 Asia/Aden = 04:59:30 UTC on 2027-06-10
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 6, 10, 4, 59, 30, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 480,
            schedulerEnabled: true,
            schedulerPollingIntervalSeconds: 15);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        // Step 1: Provision initial Admin account (MustChangePassword = true -> mandatory change)
        var bootstrapAdmin = await dbHelper.CreateTestUserAsync(
            $"e2e_adm_{suffix}", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Admin);

        using var client = factory.CreateClient();
        var schedulerState = factory.Services.GetRequiredService<DailySessionSchedulerState>();
        await WaitUntilAsync(() => schedulerState.GetSnapshot().TotalIterations >= 1 && time.PendingTimerCount >= 1);

        // Step 2 & 3: Admin Login & Mandatory Password Change
        var firstLogin = await LoginAsync(client, bootstrapAdmin.UserName!, StrongPassword);
        Assert.True(firstLogin.User.MustChangePassword);
        var chgRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/auth/change-password", firstLogin.AccessToken,
            new ChangePasswordRequestDto(StrongPassword, NewStrongPassword, NewStrongPassword));
        Assert.Equal(HttpStatusCode.OK, chgRes.StatusCode);
        var adminToken = (await chgRes.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default))!.AccessToken;

        // Step 4: Create Employee A, Employee B, Employee C (+ Employee D for reject/cancel coverage)
        async Task<(EmployeeDetailDto Dto, string Token)> CreateActiveEmployeeAsync(string tag)
        {
            var res = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken,
                new CreateEmployeeRequestDto($"Emp {tag}", $"{tag}_{suffix}", "777123456", null, Gender.Male, RoleNames.Employee, StrongPassword));
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var created = (await res.Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default))!;
            dbHelper.TrackUser(created.Id);

            var empLogin = await LoginAsync(client, created.UserName, StrongPassword);
            var pwChange = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/auth/change-password", empLogin.AccessToken,
                new ChangePasswordRequestDto(StrongPassword, NewStrongPassword, NewStrongPassword));
            Assert.Equal(HttpStatusCode.OK, pwChange.StatusCode);
            var freshToken = (await pwChange.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default))!.AccessToken;
            return (created, freshToken);
        }

        var (empA, tokenA) = await CreateActiveEmployeeAsync("empA");
        var (empB, tokenB) = await CreateActiveEmployeeAsync("empB");
        var (empC, tokenC) = await CreateActiveEmployeeAsync("empC");
        var (empR, tokenR) = await CreateActiveEmployeeAsync("empR");

        // Step 5: Configure system settings (DailyBudget = 5000, AllowedBudgetExcess = 1000, 08:00..10:50)
        var settingsDto = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/system-settings", adminToken))
            .Content.ReadFromJsonAsync<SystemSettingDto>(ContractJsonSerializerOptions.Default))!;
        var updateSettingsRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken,
            new UpdateSystemSettingRequestDto(
                settingsDto.CompanyName,
                "مطعم مسند المركزي",
                "777000111",
                5000m,
                1000m,
                new TimeOnly(8, 0),
                new TimeOnly(10, 50),
                settingsDto.RowVersion));
        Assert.Equal(HttpStatusCode.OK, updateSettingsRes.StatusCode);

        // Step 6 & 7: Create food categories and items
        var catRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-categories", adminToken,
            new CreateFoodCategoryRequestDto($"الأطباق الرئيسية_{suffix}"));
        Assert.Equal(HttpStatusCode.Created, catRes.StatusCode);
        var cat = (await catRes.Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackCategory(cat.Id);

        async Task<FoodItemDto> CreateItemAsync(string name, decimal price)
        {
            var r = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-items", adminToken,
                new CreateFoodItemRequestDto(cat.Id, $"{name}_{suffix}", "صحن", price));
            Assert.Equal(HttpStatusCode.Created, r.StatusCode);
            var item = (await r.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
            dbHelper.TrackItem(item.Id);
            return item;
        }

        var item4500 = await CreateItemAsync("مندي_دجاج", 4500m);
        var item5500 = await CreateItemAsync("زربيان_لحم", 5500m);
        var item6500 = await CreateItemAsync("وليمة_مشويات", 6500m);

        // Step 8: Automatically open daily session via hosted scheduler at 08:00:00 Asia/Aden (05:00:00 UTC)
        time.SetUtcNow(new DateTimeOffset(2027, 6, 10, 5, 0, 0, TimeSpan.Zero));
        await WaitUntilAsync(() => schedulerState.GetSnapshot().LastSafeOutcome?.Contains("Opened", StringComparison.Ordinal) == true && time.PendingTimerCount >= 1);

        // Step 9: Verify historical participants
        var sessionDate = new DateOnly(2027, 6, 10);
        DailySession openedSession;
        await using (var sScope = factory.Services.CreateAsyncScope())
        {
            var db = sScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            openedSession = await db.DailySessions.Include(s => s.Participants).SingleAsync(s => s.BusinessDate == sessionDate);
            dbHelper.TrackSession(openedSession.Id);
            Assert.Equal(5, openedSession.Participants.Count); // Admin + A + B + C + R
        }

        // Step 10: Employee A submits 4500 YER order (within budget -> Confirmed automatically)
        var putA = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokenA,
            new UpsertMyTodayOrderRequestDto([new(item4500.Id, 1, item4500.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        dbHelper.TrackOrder(putA!.Id);
        var subA = await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokenA,
            new SubmitMyTodayOrderRequestDto(putA.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(OrderStatus.Confirmed, subA!.Status);

        // Step 11: Employee B submits 5500 YER order (PendingApproval)
        var putB = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokenB,
            new UpsertMyTodayOrderRequestDto([new(item5500.Id, 1, item5500.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        dbHelper.TrackOrder(putB!.Id);
        var subB = await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokenB,
            new SubmitMyTodayOrderRequestDto(putB.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(OrderStatus.PendingApproval, subB!.Status);

        // Step 12: Employee C attempts 6500 YER -> rejected (422 ORDER_EXCEEDS_MAX_LIMIT)
        var exceedRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokenC,
            new UpsertMyTodayOrderRequestDto([new(item6500.Id, 1, item6500.Price)], null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, exceedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderExceedsMaxLimit, (await ReadProblemAsync(exceedRes)).ErrorCode);

        // Step 13 & 14: Employee C submits 4500, revises to 5500 (OrderRevision=2), then cancels order
        var putC = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokenC,
            new UpsertMyTodayOrderRequestDto([new(item4500.Id, 1, item4500.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        dbHelper.TrackOrder(putC!.Id);
        var subC = await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokenC,
            new SubmitMyTodayOrderRequestDto(putC.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        var revC = await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", tokenC,
            new ReviseAndSubmitMyOrderRequestDto([new(item5500.Id, 1, item5500.Price)], subC!.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(2, revC!.OrderRevision);
        var cancelC = await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/cancel", tokenC,
            new ConcurrencyCommandDto(revC.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(OrderStatus.Cancelled, cancelC!.Status);

        // Employee R submits 5500 pending excess (to be rejected in Step 17)
        var putR = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokenR,
            new UpsertMyTodayOrderRequestDto([new(item5500.Id, 1, item5500.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        dbHelper.TrackOrder(putR!.Id);
        var subR = await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokenR,
            new SubmitMyTodayOrderRequestDto(putR.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);

        // Step 15: Administrator submits personal 5500 YER excess order
        var putAdm = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", adminToken,
            new UpsertMyTodayOrderRequestDto([new(item5500.Id, 1, item5500.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        dbHelper.TrackOrder(putAdm!.Id);
        var subAdm = await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", adminToken,
            new SubmitMyTodayOrderRequestDto(putAdm.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);

        // Step 16 & 17: Admin approves B and self-approves Admin; Admin rejects Employee R
        var appB = await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{subB.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(subB.OrderRevision, "موافق", subB.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        var appAdm = await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{subAdm!.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(subAdm.OrderRevision, "اعتماد شخصي", subAdm.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        var rejR = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{subR!.Id}/reject", adminToken,
            new OrderApprovalDecisionRequestDto(subR.OrderRevision, "مرفوض", subR.RowVersion));
        Assert.Equal(HttpStatusCode.OK, rejR.StatusCode);

        // Step 18 & 19: Auto-close session at 10:50:00 -> employee order mutations blocked
        time.SetUtcNow(new DateTimeOffset(2027, 6, 10, 7, 50, 0, TimeSpan.Zero));
        await WaitUntilAsync(() => schedulerState.GetSnapshot().LastSafeOutcome?.Contains("Closed(1)", StringComparison.Ordinal) == true && time.PendingTimerCount >= 1);

        var postCutoffAttempt = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokenA,
            new UpsertMyTodayOrderRequestDto([new(item4500.Id, 1, item4500.Price)], null));
        Assert.Equal(HttpStatusCode.Conflict, postCutoffAttempt.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderCutoffPassed, (await ReadProblemAsync(postCutoffAttempt)).ErrorCode);

        // Step 20: Export restaurant PDF (Closed -> Exported)
        var sessPreExport = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{openedSession.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);
        var exportRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{openedSession.Id}/export", adminToken,
            new ConcurrencyCommandDto(sessPreExport!.RowVersion));
        Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
        var pdfBytes = await exportRes.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
        using (var pdfDoc = PdfDocument.Open(pdfBytes))
        {
            var pdfText = pdfDoc.GetPage(1).Text.Replace("\0", string.Empty);
            Assert.Contains("15,500", pdfText); // 4500 + 5500 + 5500
            Assert.DoesNotContain(empA.FullName, pdfText);
        }

        // Step 21, 22, 23, 24: Collect B -> Reverse with reason -> Recollect B -> Duplicate OperationId idempotent replay
        var colOpIdB = Guid.NewGuid();
        var colB1 = await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{subB.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(colOpIdB, appB!.OrderRevision, appB.RowVersion, "تم الاستلام")))
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default);
        Assert.False(colB1!.IsIdempotentRetry);
        Assert.Equal(500m, colB1.CollectedExcessAmount);

        var revOpIdB = Guid.NewGuid();
        var revB = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{colB1.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(revOpIdB, "تصحيح إدخال خاطئ"));
        Assert.Equal(HttpStatusCode.OK, revB.StatusCode);

        var bLatest = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{subB.Id}", adminToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
        var reCollectOpIdB = Guid.NewGuid();
        var colB2 = await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{subB.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(reCollectOpIdB, bLatest!.OrderRevision, bLatest.RowVersion, "إعادة تحصيل صحيحة")))
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(ExcessPaymentStatus.Paid, colB2!.CurrentPaymentStatus);

        // Step 24: Replay same reCollectOpIdB -> IsIdempotentRetry = true without duplicate row
        var colB2Replay = await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{subB.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(reCollectOpIdB, bLatest.OrderRevision, bLatest.RowVersion, "إعادة تحصيل صحيحة")))
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default);
        Assert.True(colB2Replay!.IsIdempotentRetry);

        // Step 25: Attempt completion with Admin's 500 excess unpaid -> blocked (409)
        var sessPostExport = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{openedSession.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);
        var blockedComp = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{openedSession.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1200m, sessPostExport!.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, blockedComp.StatusCode);
        Assert.Equal(ApiErrorCodes.SessionCompletionBlockedUnpaidExcess, (await ReadProblemAsync(blockedComp)).ErrorCode);

        // Step 26 & 27: Collect Admin's remaining 500 excess -> Complete with delivery fee = 1200 YER
        var colAdm = await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{subAdm.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), appAdm!.OrderRevision, appAdm.RowVersion, "تحصيل المشرف")))
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(ExcessPaymentStatus.Paid, colAdm!.CurrentPaymentStatus);

        var compOk = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{openedSession.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1200m, sessPostExport.RowVersion));
        Assert.Equal(HttpStatusCode.OK, compOk.StatusCode);

        // Step 28, 29, 30, 31: Verify Daily, Period, Participation reports & Audit logs
        var daily = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2027-06-10", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.Complete, daily!.FinancialCompletenessStatus);
        Assert.Equal(5, daily.EligibleEmployeesCount);
        Assert.Equal(3, daily.ConfirmedOrdersCount); // A (4500) + B (5500) + Admin (5500)
        Assert.Equal(15500m, daily.TotalMealCost);
        Assert.Equal(14500m, daily.TotalCompanyFoodShare);
        Assert.Equal(1000m, daily.TotalEmployeeExcess);
        Assert.Equal(1000m, daily.TotalCollectedExcess);
        Assert.Equal(0m, daily.TotalOutstandingExcess);
        Assert.Equal(1200m, daily.DeliveryFee);
        Assert.Equal(15700m, daily.CompanyTotalCost);
        Assert.Equal(16700m, daily.GrandTotal);
        Assert.Equal(1, daily.SelfApprovedOrdersCount);

        var period = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/period-financial?fromDate=2027-06-10&toDate=2027-06-10", adminToken))
            .Content.ReadFromJsonAsync<PeriodFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(16700m, period!.GrandTotal);

        var part = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/employee-participation?fromDate=2027-06-10&toDate=2027-06-10&page=1&pageSize=20", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<EmployeeParticipationReportItemDto>>(ContractJsonSerializerOptions.Default);
        Assert.Equal(5, part!.TotalCount);
        Assert.Equal(1, Assert.Single(part.Items, i => i.UserId == empC.Id).CancelledOrdersCount);
        Assert.Equal(1, Assert.Single(part.Items, i => i.UserId == empR.Id).RejectedOrdersCount);

        var auditRes = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/audit-logs?entityType=DailySession&entityId={openedSession.Id}", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<AuditLogDto>>(ContractJsonSerializerOptions.Default);
        Assert.Contains(auditRes!.Items, a => a.Action == "DailySessionAutoOpened" && a.ActorType == AuditActorType.System);
        Assert.Contains(auditRes.Items, a => a.Action == "DailySessionAutoClosed" && a.ActorType == AuditActorType.System);
        Assert.Contains(auditRes.Items, a => a.Action == "DailySessionExported");
        Assert.Contains(auditRes.Items, a => a.Action == "DailySessionCompleted");

        // Step 32: Reversal blocked post-completion
        var postRev = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{colAdm.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "متأخر"));
        Assert.Equal(HttpStatusCode.Conflict, postRev.StatusCode);
        Assert.Equal(ApiErrorCodes.ReversalBlockedAfterCompletion, (await ReadProblemAsync(postRev)).ErrorCode);

        // Step 33: Historical PDF re-download succeeds after completion
        var histPdfRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{openedSession.Id}/export/pdf", adminToken);
        Assert.Equal(HttpStatusCode.OK, histPdfRes.StatusCode);
        Assert.Equal("application/pdf", histPdfRes.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task EndToEnd_ZeroOrderSessionScenario_CompletesWithZeroTotalsNullExportMetadata_DistinctFromMissing()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 6, 11, 4, 59, 45, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 480,
            schedulerEnabled: true,
            schedulerPollingIntervalSeconds: 15);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = await dbHelper.CreateTestUserAsync($"zo_adm_{suffix}", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"zo_emp_{suffix}", StrongPassword, true, false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var state = factory.Services.GetRequiredService<DailySessionSchedulerState>();
        await WaitUntilAsync(() => state.GetSnapshot().TotalIterations >= 1 && time.PendingTimerCount >= 1);

        time.SetUtcNow(new DateTimeOffset(2027, 6, 11, 5, 0, 5, TimeSpan.Zero));
        await WaitUntilAsync(() => state.GetSnapshot().LastSafeOutcome?.Contains("Opened", StringComparison.Ordinal) == true && time.PendingTimerCount >= 1);

        var sessionDate = new DateOnly(2027, 6, 11);
        int sessionId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sess = await db.DailySessions.Include(s => s.Participants).SingleAsync(s => s.BusinessDate == sessionDate);
            sessionId = sess.Id;
            dbHelper.TrackSession(sessionId);
            Assert.Equal(2, sess.Participants.Count);
        }

        time.SetUtcNow(new DateTimeOffset(2027, 6, 11, 7, 50, 0, TimeSpan.Zero));
        await WaitUntilAsync(() => state.GetSnapshot().LastSafeOutcome?.Contains("Closed(1)", StringComparison.Ordinal) == true && time.PendingTimerCount >= 1);

        var adminToken = (await LoginAsync(client, admin.UserName!, StrongPassword)).AccessToken;
        var detail = await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{sessionId}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.True(detail!.CanCompleteZeroOrder);

        var compRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{sessionId}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.ZeroOrder, null, null, 0m, detail.RowVersion));
        Assert.Equal(HttpStatusCode.OK, compRes.StatusCode);
        var completed = (await compRes.Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Null(completed.ExportedAtUtc);
        Assert.Null(completed.ExportedByUserId);
        Assert.Equal(0m, completed.DeliveryFee);

        var zeroReport = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2027-06-11", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.ZeroOrderCompleted, zeroReport!.FinancialCompletenessStatus);
        Assert.True(zeroReport.SessionExists);
        Assert.Equal(0m, zeroReport.GrandTotal);
        Assert.Equal(2, zeroReport.EligibleEmployeesCount);

        var missingReport = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2027-06-12", adminToken))
            .Content.ReadFromJsonAsync<DailyFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(FinancialCompletenessStatus.MissingSession, missingReport!.FinancialCompletenessStatus);
        Assert.False(missingReport.SessionExists);
    }

    [Fact]
    public async Task SecurityAndReliability_Idor_JwtClaims_Revocation_AndStaleSchedulerHeartbeat()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 6, 13, 5, 30, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = await dbHelper.CreateTestUserAsync($"sec_adm_{suffix}", StrongPassword, true, false, RoleNames.Admin);
        var empA = await dbHelper.CreateTestUserAsync($"sec_a_{suffix}", StrongPassword, true, false, RoleNames.Employee);
        var empB = await dbHelper.CreateTestUserAsync($"sec_b_{suffix}", StrongPassword, true, false, RoleNames.Employee);

        var session = await dbHelper.CreateTestDailySessionAsync(
            new DateOnly(2027, 6, 13), DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50));

        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cat = new FoodCategory { Name = $"SecCat_{suffix}", IsActive = true };
            db.FoodCategories.Add(cat);
            await db.SaveChangesAsync();
            dbHelper.TrackCategory(cat.Id);

            var item = new FoodItem { FoodCategoryId = cat.Id, Name = $"SecItem_{suffix}", Unit = "حبة", Price = 1000m, IsAvailable = true };
            db.FoodItems.Add(item);
            db.DailyParticipants.AddRange(
                new DailyParticipant { DailySessionId = session.Id, UserId = empA.Id, EmployeeFullNameSnapshot = empA.FullName },
                new DailyParticipant { DailySessionId = session.Id, UserId = empB.Id, EmployeeFullNameSnapshot = empB.FullName });
            await db.SaveChangesAsync();
            dbHelper.TrackItem(item.Id);

            using var client = factory.CreateClient();
            var loginA = await LoginAsync(client, empA.UserName!, StrongPassword);
            var loginB = await LoginAsync(client, empB.UserName!, StrongPassword);

            // Verify raw SecurityStamp never exists inside JWT claims
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(loginA.AccessToken);
            Assert.DoesNotContain(jwt.Claims, c => c.Type.Contains("SecurityStamp", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(empA.SecurityStamp!, loginA.AccessToken);

            // Employee A creates order
            var putA = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", loginA.AccessToken,
                new UpsertMyTodayOrderRequestDto([new(item.Id, 1, item.Price)], null)))
                .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
            dbHelper.TrackOrder(putA!.Id);

            // IDOR: Employee B reading Employee A's order -> 403 AUTH_RESOURCE_FORBIDDEN
            var idorRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{putA.Id}", loginB.AccessToken);
            Assert.Equal(HttpStatusCode.Forbidden, idorRes.StatusCode);
            Assert.Equal(ApiErrorCodes.AuthResourceForbidden, (await ReadProblemAsync(idorRes)).ErrorCode);

            // Global logout revokes token across calls -> 401 AUTH_TOKEN_REVOKED
            Assert.Equal(HttpStatusCode.NoContent, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/auth/logout", loginA.AccessToken)).StatusCode);
            var revokedRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", loginA.AccessToken);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedRes.StatusCode);
            Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(revokedRes)).ErrorCode);
        }

        // Section 23: Stale scheduler heartbeat detected as Unhealthy even with ConsecutiveFailures == 0
        var schedState = new DailySessionSchedulerState();
        var hcTime = new MutableTestTimeProvider(new DateTimeOffset(2027, 6, 13, 6, 0, 0, TimeSpan.Zero));
        var hc = new DailySessionSchedulerHealthCheck(
            schedState,
            Options.Create(new DailySessionSchedulerOptions { Enabled = true, PollingIntervalSeconds = 15 }),
            hcTime);

        schedState.RecordStarted(true, hcTime.GetUtcNow());
        schedState.RecordIterationSucceeded(hcTime.GetUtcNow(), "Tick:AlreadyOpen");
        Assert.Equal(HealthStatus.Healthy, (await hc.CheckHealthAsync(new HealthCheckContext())).Status);

        hcTime.Advance(TimeSpan.FromSeconds(121)); // Exceeds 120s stale heartbeat threshold without incrementing failure counter
        var staleHealth = await hc.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, staleHealth.Status);
        Assert.Contains("stale", staleHealth.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RepresentativePerformanceBenchmark_WarmLatenciesP95AndZeroErrors()
    {
        var anchorDate = new DateOnly(2028, 12, 31);
        var fromDate = new DateOnly(2028, 1, 1); // 366 days
        var time = new MutableTestTimeProvider(new DateTimeOffset(2028, 12, 31, 6, 0, 0, TimeSpan.Zero));

        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = await dbHelper.CreateTestUserAsync($"bm_adm_{suffix}", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"bm_emp_{suffix}", StrongPassword, true, false, RoleNames.Employee);

        int withinId, excessId, closedSessionId;
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cat = new FoodCategory { Name = $"BmCat_{suffix}", IsActive = true };
            db.FoodCategories.Add(cat);
            await db.SaveChangesAsync();
            dbHelper.TrackCategory(cat.Id);

            var within = new FoodItem { FoodCategoryId = cat.Id, Name = $"BmW_{suffix}", Unit = "صحن", Price = 3000m, IsAvailable = true };
            var excess = new FoodItem { FoodCategoryId = cat.Id, Name = $"BmE_{suffix}", Unit = "نفر", Price = 5400m, IsAvailable = true };
            db.FoodItems.AddRange(within, excess);
            await db.SaveChangesAsync();
            dbHelper.TrackItem(within.Id);
            dbHelper.TrackItem(excess.Id);
            withinId = within.Id;
            excessId = excess.Id;

            var sessions = new List<DailySession>(366);
            for (var d = fromDate; d <= anchorDate; d = d.AddDays(1))
            {
                var isToday = d == anchorDate;
                var isClosedSample = d == anchorDate.AddDays(-1);
                sessions.Add(new DailySession
                {
                    BusinessDate = d,
                    Status = isToday ? DailySessionStatus.Open : isClosedSample ? DailySessionStatus.Exported : DailySessionStatus.Completed,
                    BasicBudget = 5000m,
                    AllowedBudgetExcess = 500m,
                    OpeningTime = new TimeOnly(8, 0),
                    ClosingTime = new TimeOnly(10, 50),
                    RestaurantName = "مطعم القياس",
                    OpenedAtUtc = d.ToDateTime(new TimeOnly(5, 0), DateTimeKind.Utc),
                    ClosedAtUtc = isToday ? null : d.ToDateTime(new TimeOnly(7, 50), DateTimeKind.Utc),
                    ExportedAtUtc = isToday ? null : d.ToDateTime(new TimeOnly(8, 0), DateTimeKind.Utc),
                    ExportedByUserId = isToday ? null : admin.Id,
                    CompletedAtUtc = (isToday || isClosedSample) ? null : d.ToDateTime(new TimeOnly(8, 30), DateTimeKind.Utc),
                    CompletedByUserId = (isToday || isClosedSample) ? null : admin.Id,
                    DeliveryFee = (isToday || isClosedSample) ? null : 500m
                });
            }

            db.DailySessions.AddRange(sessions);
            await db.SaveChangesAsync();
            foreach (var ds in sessions) dbHelper.TrackSession(ds.Id);
            closedSessionId = sessions[^2].Id;

            var parts = sessions.Select(ds => new DailyParticipant { DailySessionId = ds.Id, UserId = emp.Id, EmployeeFullNameSnapshot = emp.FullName }).ToList();
            db.DailyParticipants.AddRange(parts);
            await db.SaveChangesAsync();

            var histOrders = new List<Order>(365);
            for (var i = 0; i < 365; i++)
            {
                var ord = new Order
                {
                    DailyParticipantId = parts[i].Id,
                    Status = OrderStatus.Confirmed,
                    OrderRevision = 1,
                    SubmittedAtUtc = sessions[i].BusinessDate.ToDateTime(new TimeOnly(5, 30), DateTimeKind.Utc)
                };
                ord.Items.Add(new OrderItem
                {
                    FoodItemId = withinId,
                    FoodItemNameSnapshot = "وجبة قياس",
                    UnitSnapshot = "صحن",
                    UnitPriceSnapshot = 3000m,
                    Quantity = 1
                });
                histOrders.Add(ord);
            }
            db.Orders.AddRange(histOrders);
            await db.SaveChangesAsync();
            foreach (var o in histOrders) dbHelper.TrackOrder(o.Id);
        }

        using var client = factory.CreateClient();
        var adminToken = (await LoginAsync(client, admin.UserName!, StrongPassword)).AccessToken;
        var empToken = (await LoginAsync(client, emp.UserName!, StrongPassword)).AccessToken;

        async Task MeasureAsync(string label, Func<Task> op, int iterations = 10)
        {
            var coldSw = Stopwatch.StartNew();
            await op();
            coldSw.Stop();

            var samples = new List<double>(iterations);
            for (var i = 0; i < iterations; i++)
            {
                var sw = Stopwatch.StartNew();
                await op();
                sw.Stop();
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            output.WriteLine($"PERF | {label,-28} | Cold={coldSw.Elapsed.TotalMilliseconds:F1}ms | Median={Percentile(samples, 0.50):F1}ms | P95={Percentile(samples, 0.95):F1}ms");
        }

        await MeasureAsync("Login", () => LoginAsync(client, emp.UserName!, StrongPassword));
        await MeasureAsync("ActiveMenu", async () => Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/food-items/menu", empToken)).StatusCode));
        await MeasureAsync("CurrentSession", async () => Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions/current", empToken)).StatusCode));
        await MeasureAsync("MyTodayOrder", async () => Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", empToken)).StatusCode));

        // Submit + Approve single measured mutation cycle
        var putRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken, new UpsertMyTodayOrderRequestDto([new(excessId, 1, 5400m)], null));
        var draft = (await putRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        var swSubmit = Stopwatch.StartNew();
        var subRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", empToken, new SubmitMyTodayOrderRequestDto(draft.RowVersion));
        swSubmit.Stop();
        Assert.Equal(HttpStatusCode.OK, subRes.StatusCode);
        var pending = (await subRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;

        var swApprove = Stopwatch.StartNew();
        var appRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pending.Id}/approve", adminToken, new OrderApprovalDecisionRequestDto(pending.OrderRevision, "ok", pending.RowVersion));
        swApprove.Stop();
        Assert.Equal(HttpStatusCode.OK, appRes.StatusCode);
        output.WriteLine($"PERF | {"OrderSubmit (single)",-28} | Measured={swSubmit.Elapsed.TotalMilliseconds:F1}ms");
        output.WriteLine($"PERF | {"OrderApprove (single)",-28} | Measured={swApprove.Elapsed.TotalMilliseconds:F1}ms");

        await MeasureAsync("PdfHistoricalDownload", async () => Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{closedSessionId}/export/pdf", adminToken)).StatusCode));
        await MeasureAsync("DailyFinancialReport", async () => Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/daily-financial?businessDate=2028-12-30", adminToken)).StatusCode));
        await MeasureAsync("PeriodReport366Days", async () => Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/reports/period-financial?fromDate={fromDate:yyyy-MM-dd}&toDate={anchorDate:yyyy-MM-dd}", adminToken)).StatusCode), iterations: 5);
        await MeasureAsync("AuditLogsPaged", async () => Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/audit-logs?page=1&pageSize=20", adminToken)).StatusCode));
    }

    [Fact]
    public async Task ReportConsistency_ConcurrentSessionCreationAndCategoryDeactivationVsSubmission()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 6, 14, 5, 15, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = await dbHelper.CreateTestUserAsync($"rc_adm_{suffix}", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"rc_emp_{suffix}", StrongPassword, true, false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = (await LoginAsync(client, admin.UserName!, StrongPassword)).AccessToken;
        var empToken = (await LoginAsync(client, emp.UserName!, StrongPassword)).AccessToken;

        // 1. Run period report concurrently while OpenTodaySessionAsync creates today's new session
        await using var scope = factory.Services.CreateAsyncScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();

        var reportTask = SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/reports/period-financial?fromDate=2027-06-14&toDate=2027-06-14", adminToken);
        var openTask = lifecycle.OpenTodaySessionAsync();
        await Task.WhenAll(reportTask, openTask);

        var openRes = await openTask;
        Assert.Equal(SessionOpeningOutcome.Opened, openRes.Outcome);
        dbHelper.TrackSession(openRes.DailySessionId!.Value);

        var reportRes = await reportTask;
        Assert.Equal(HttpStatusCode.OK, reportRes.StatusCode);
        var report = (await reportRes.Content.ReadFromJsonAsync<PeriodFinancialReportDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(report.SessionsCount is 0 or 1);
        Assert.Equal(0m, report.TotalMealCost);

        // 2. Category deactivation vs OrderSubmission -> category inactive blocks subsequent submission cleanly
        var cat = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-categories", adminToken,
            new CreateFoodCategoryRequestDto($"RcCat_{suffix}"))).Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackCategory(cat.Id);

        var item = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-items", adminToken,
            new CreateFoodItemRequestDto(cat.Id, $"RcItem_{suffix}", "صحن", 3000m))).Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackItem(item.Id);

        var draft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([new(item.Id, 1, item.Price)], null))).Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-categories/{cat.Id}/status", adminToken,
            new SetFoodCategoryStatusRequestDto(false))).StatusCode);

        var subFail = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", empToken,
            new SubmitMyTodayOrderRequestDto(draft.RowVersion));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, subFail.StatusCode);
        Assert.Equal(ApiErrorCodes.FoodItemUnavailable, (await ReadProblemAsync(subFail)).ErrorCode);
    }
}

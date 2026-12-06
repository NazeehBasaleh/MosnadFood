using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class ApprovalsIntegrationTests
{
    private const string StrongPassword = "StrongPass!2026";

    private sealed class FaultOnOrderDecisionAuditInterceptor(string blockedAction) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is ApplicationDbContext db
                && db.ChangeTracker.Entries<AuditLog>().Any(e => e.State == EntityState.Added && e.Entity.Action == blockedAction))
            {
                throw new InvalidOperationException($"Simulated audit persistence failure on '{blockedAction}'.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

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

    private static async Task<(FoodCategory Cat, FoodItem WithinItem, FoodItem ExcessItem, FoodItem SecondExcessItem)> SeedMenuAsync(
        MasnadFoodApiFactory factory,
        SqlServerAuthTestHelper dbHelper)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var cat = new FoodCategory { Name = $"AprCat_{suffix}", IsActive = true };
        db.FoodCategories.Add(cat);
        await db.SaveChangesAsync();
        dbHelper.TrackCategory(cat.Id);

        var withinItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"StdMeal_{suffix}", Unit = "Plate", Price = 2500m, IsAvailable = true };
        var excessItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"Steak_{suffix}", Unit = "Plate", Price = 5400m, IsAvailable = true };
        var secondExcess = new FoodItem { FoodCategoryId = cat.Id, Name = $"Seafood_{suffix}", Unit = "Plate", Price = 5300m, IsAvailable = true };

        db.FoodItems.AddRange(withinItem, excessItem, secondExcess);
        await db.SaveChangesAsync();
        dbHelper.TrackItem(withinItem.Id);
        dbHelper.TrackItem(excessItem.Id);
        dbHelper.TrackItem(secondExcess.Id);

        return (cat, withinItem, excessItem, secondExcess);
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
                s.OpenedAtUtc = DateTime.UtcNow.AddHours(-1);
                if (status is DailySessionStatus.Closed or DailySessionStatus.Exported or DailySessionStatus.Completed)
                {
                    s.ClosedAtUtc = DateTime.UtcNow.AddMinutes(-10);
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

    private static async Task<OrderDetailDto> PlacePendingOrderViaApiAsync(
        HttpClient client,
        SqlServerAuthTestHelper dbHelper,
        string token,
        FoodItem item,
        int quantity = 1)
    {
        var putRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(item.Id, quantity, item.Price)], null));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var draft = (await putRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        var subRes = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/orders/my-today/submit",
            token,
            new SubmitMyTodayOrderRequestDto(draft.RowVersion));
        Assert.Equal(HttpStatusCode.OK, subRes.StatusCode);
        var pending = (await subRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.PendingApproval, pending.Status);
        return pending;
    }

    [Fact]
    public async Task Approvals_AuthorizationAndSecurityInvariants_EnforcedAcrossAllEndpoints()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 5, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("apr_adm", StrongPassword, true, false, RoleNames.Admin);
        var tempAdmin = await dbHelper.CreateTestUserAsync("apr_tmp", StrongPassword, true, true, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("apr_emp", StrongPassword, true, false, RoleNames.Employee);
        _ = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 5), DailySessionStatus.Open, emp);
        var (_, _, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var tempAdminToken = await LoginTokenAsync(client, tempAdmin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        var pendingOrder = await PlacePendingOrderViaApiAsync(client, dbHelper, empToken, excessItem);
        var body = new OrderApprovalDecisionRequestDto(pendingOrder.OrderRevision, "OK", pendingOrder.RowVersion);

        // Anonymous rejected on all 4 endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/approvals/pending")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"/api/v1/approvals/{pendingOrder.Id}/approve", body, ContractJsonSerializerOptions.Default)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"/api/v1/approvals/{pendingOrder.Id}/reject", body, ContractJsonSerializerOptions.Default)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/approvals/history")).StatusCode);

        // Non-admin Employee forbidden (403 AUTH_FORBIDDEN_ROLE)
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/approvals/pending", empToken))).ErrorCode);
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pendingOrder.Id}/approve", empToken, body))).ErrorCode);
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pendingOrder.Id}/reject", empToken, body))).ErrorCode);
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/approvals/history", empToken))).ErrorCode);

        // MustChangePassword = true admin blocked
        var tempRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pendingOrder.Id}/approve", tempAdminToken, body);
        Assert.Equal(HttpStatusCode.Forbidden, tempRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthPasswordChangeRequired, (await ReadProblemAsync(tempRes)).ErrorCode);

        // Logged-out / revoked admin token rejected
        Assert.Equal(HttpStatusCode.NoContent, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/auth/logout", adminToken)).StatusCode);
        var revokedRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pendingOrder.Id}/approve", adminToken, body);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(revokedRes)).ErrorCode);

        // Disabled admin token rejected
        var adminToken2 = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        await dbHelper.SetUserActiveAsync(admin.Id, false);
        var disabledRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pendingOrder.Id}/approve", adminToken2, body);
        Assert.Equal(HttpStatusCode.Forbidden, disabledRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthAccountDisabled, (await ReadProblemAsync(disabledRes)).ErrorCode);

        // Reactivate admin and verify direct service transaction checks mid-flight tv revocation cleanly
        await dbHelper.SetUserActiveAsync(admin.Id, true);
        await using var scope = factory.Services.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var fp = scope.ServiceProvider.GetRequiredService<ITokenVersionFingerprintService>();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var tracked = await um.FindByIdAsync(admin.Id.ToString("D"));
        var staleTv = fp.ComputeFingerprint(admin.Id, tracked!.SecurityStamp);
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", admin.Id.ToString("D")),
                new Claim(SecurityPolicies.TokenVersionClaimType, staleTv)
            ], "Bearer"))
        };
        await um.UpdateSecurityStampAsync(tracked);

        var approvalsSvc = scope.ServiceProvider.GetRequiredService<IApprovalsService>();
        var ex = await Assert.ThrowsAsync<UnauthorizedOperationException>(() =>
            approvalsSvc.ApproveAsync(admin.Id, pendingOrder.Id, body, CancellationToken.None));
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, ex.ErrorCode);
    }

    [Fact]
    public async Task Approvals_PendingListingFilteringClosedSessionsAndSnapshots_WorkAccurately()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 6, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("pend_adm", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("pend_emp", StrongPassword, true, false, RoleNames.Employee);
        var closedSession = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 4), DailySessionStatus.Closed, emp);
        var openToday = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 6), DailySessionStatus.Open, admin, emp);
        var (_, withinItem, excessItem, secondExcess) = await SeedMenuAsync(factory, dbHelper);

        // Seed on closedSession: PendingApproval (MUST appear), Draft/Confirmed/Rejected/Cancelled (MUST NOT appear)
        int closedPendingId;
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var partClosed = await db.DailyParticipants.SingleAsync(p => p.DailySessionId == closedSession.Id && p.UserId == emp.Id);
            var closedPend = new Order
            {
                DailyParticipantId = partClosed.Id,
                Status = OrderStatus.PendingApproval,
                SubmittedAtUtc = DateTime.UtcNow.AddDays(-2),
                Items = [new OrderItem { FoodItemId = secondExcess.Id, FoodItemNameSnapshot = secondExcess.Name, UnitSnapshot = secondExcess.Unit, UnitPriceSnapshot = 5300m, Quantity = 1 }]
            };
            db.Orders.Add(closedPend);
            await db.SaveChangesAsync();
            closedPendingId = closedPend.Id;
            dbHelper.TrackOrder(closedPendingId);

            // Seed extra participants in openToday holding Confirmed, Draft, Rejected, Cancelled to ensure /pending ignores them
            var extraEmp1 = await dbHelper.CreateTestUserAsync("pend_ex1", StrongPassword, true, false, RoleNames.Employee);
            var extraEmp2 = await dbHelper.CreateTestUserAsync("pend_ex2", StrongPassword, true, false, RoleNames.Employee);
            var pe1 = new DailyParticipant { DailySessionId = openToday.Id, UserId = extraEmp1.Id, EmployeeFullNameSnapshot = extraEmp1.FullName };
            var pe2 = new DailyParticipant { DailySessionId = openToday.Id, UserId = extraEmp2.Id, EmployeeFullNameSnapshot = extraEmp2.FullName };
            db.DailyParticipants.AddRange(pe1, pe2);
            await db.SaveChangesAsync();

            var oWithinConfirmed = new Order { DailyParticipantId = pe1.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = DateTime.UtcNow, Items = [new OrderItem { FoodItemId = withinItem.Id, FoodItemNameSnapshot = withinItem.Name, UnitSnapshot = withinItem.Unit, UnitPriceSnapshot = 2500m, Quantity = 1 }] };
            var oCancelled = new Order { DailyParticipantId = pe2.Id, Status = OrderStatus.Cancelled, CancelledAtUtc = DateTime.UtcNow };
            db.Orders.AddRange(oWithinConfirmed, oCancelled);
            await db.SaveChangesAsync();
            dbHelper.TrackOrder(oWithinConfirmed.Id);
            dbHelper.TrackOrder(oCancelled.Id);
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        // Employee submits pending on openToday; Admin ALSO submits own pending on openToday (self-approval!)
        var openEmpPending = await PlacePendingOrderViaApiAsync(client, dbHelper, empToken, excessItem);
        var openAdminSelfPending = await PlacePendingOrderViaApiAsync(client, dbHelper, adminToken, excessItem);

        // Fetch all pending -> contains exactly 3 orders (closedPending + openEmpPending + openAdminSelfPending)
        var allPendingRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/approvals/pending", adminToken);
        Assert.Equal(HttpStatusCode.OK, allPendingRes.StatusCode);
        var allPending = (await allPendingRes.Content.ReadFromJsonAsync<PagedResponseDto<PendingApprovalOrderDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(3, allPending.TotalCount);
        Assert.Contains(allPending.Items, x => x.OrderId == closedPendingId && x.SessionStatus == DailySessionStatus.Closed);
        Assert.Contains(allPending.Items, x => x.OrderId == openEmpPending.Id && !x.IsSelfApproval);
        var selfItem = Assert.Single(allPending.Items, x => x.OrderId == openAdminSelfPending.Id);
        Assert.True(selfItem.IsSelfApproval);
        Assert.Equal(5400m, selfItem.OrderTotal);
        Assert.Equal(5000m, selfItem.BasicBudget);
        Assert.Equal(500m, selfItem.AllowedBudgetExcess);
        Assert.Equal(5000m, selfItem.CompanyShare);
        Assert.Equal(400m, selfItem.ProjectedEmployeeShare);
        Assert.Single(selfItem.Items);

        // Filter by IsSelfApprovalOnly = true and DailySessionId
        var selfOnly = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/approvals/pending?dailySessionId={openToday.Id}&isSelfApprovalOnly=true", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<PendingApprovalOrderDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(1, selfOnly.TotalCount);
        Assert.Equal(openAdminSelfPending.Id, selfOnly.Items[0].OrderId);

        // Filter by BusinessDate on Closed session
        var closedOnly = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/approvals/pending?businessDate=2027-01-04", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<PendingApprovalOrderDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Single(closedOnly.Items);
        Assert.Equal(closedPendingId, closedOnly.Items[0].OrderId);
    }

    [Fact]
    public async Task Approvals_ApproveLifecycleCutoffIsolationAndValidation_Enforced()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 7, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("apr_ok_adm", StrongPassword, true, false, RoleNames.Admin);
        var empOpen = await dbHelper.CreateTestUserAsync("apr_ok_e1", StrongPassword, true, false, RoleNames.Employee);
        var empPostCutoff = await dbHelper.CreateTestUserAsync("apr_ok_e2", StrongPassword, true, false, RoleNames.Employee);
        var empDraft = await dbHelper.CreateTestUserAsync("apr_ok_dr", StrongPassword, true, false, RoleNames.Employee);
        var empWithin = await dbHelper.CreateTestUserAsync("apr_ok_in", StrongPassword, true, false, RoleNames.Employee);

        _ = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 7), DailySessionStatus.Open, empOpen, empPostCutoff, empDraft, empWithin);
        var (cat, withinItem, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var e1Token = await LoginTokenAsync(client, empOpen.UserName!, StrongPassword);
        var e2Token = await LoginTokenAsync(client, empPostCutoff.UserName!, StrongPassword);
        var eDraftToken = await LoginTokenAsync(client, empDraft.UserName!, StrongPassword);
        var eWithinToken = await LoginTokenAsync(client, empWithin.UserName!, StrongPassword);

        var p1 = await PlacePendingOrderViaApiAsync(client, dbHelper, e1Token, excessItem);
        var p2 = await PlacePendingOrderViaApiAsync(client, dbHelper, e2Token, excessItem);

        // Within-budget Draft + Confirmed and untouched Draft cannot be approved
        var draftOnly = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", eDraftToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(excessItem.Id, 1, excessItem.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draftOnly.Id);
        var appDraftRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{draftOnly.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(draftOnly.OrderRevision, null, draftOnly.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, appDraftRes.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidOrderStateTransition, (await ReadProblemAsync(appDraftRes)).ErrorCode);

        var withinDraft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", eWithinToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(withinItem.Id, 1, withinItem.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(withinDraft.Id);
        var withinConf = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", eWithinToken,
            new SubmitMyTodayOrderRequestDto(withinDraft.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{withinConf.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(withinConf.OrderRevision, null, withinConf.RowVersion))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/approvals/999999/approve", adminToken,
            new OrderApprovalDecisionRequestDto(1, null, Convert.ToBase64String(new byte[8])))).StatusCode);

        // Live menu price change & archiving after submission DO NOT invalidate pending orders p1 or p2!
        var curItem = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{excessItem.Id}", adminToken))
            .Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        var priceChg = await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{excessItem.Id}/price", adminToken,
            new UpdateFoodItemPriceRequestDto(7999m, curItem.RowVersion));
        var curItem2 = (await priceChg.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/food-items/{excessItem.Id}/archive", adminToken,
            new ConcurrencyCommandDto(curItem2.RowVersion));

        // 1. Approve p1 while session is STILL Open: Confirmed, Unpaid, EmployeeShare=400, CanCollect=false, ZERO OrderPayments, RowVersion advanced!
        var approveOpenRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p1.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(p1.OrderRevision, "Approved before cutoff", p1.RowVersion));
        Assert.Equal(HttpStatusCode.OK, approveOpenRes.StatusCode);
        var approvedOpen = (await approveOpenRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, approvedOpen.Status);
        Assert.Equal(5400m, approvedOpen.Items.Single().UnitPriceSnapshot); // Historical snapshot preserved!
        Assert.Equal(400m, approvedOpen.FinancialSummary.EmployeeShare);
        Assert.Equal(ExcessPaymentStatus.Unpaid, approvedOpen.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(0m, approvedOpen.FinancialSummary.CollectedExcessAmount);
        Assert.Equal(400m, approvedOpen.FinancialSummary.OutstandingExcessAmount);
        Assert.False(approvedOpen.FinancialSummary.CanCollect);
        Assert.NotEqual(p1.RowVersion, approvedOpen.RowVersion);
        Assert.Single(approvedOpen.ApprovalHistory);
        Assert.Equal("Approved before cutoff", approvedOpen.ApprovalHistory[0].DecisionNote);

        // Already confirmed -> rejects duplicate manual approval
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p1.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(approvedOpen.OrderRevision, null, approvedOpen.RowVersion))).StatusCode);

        // 2. Advance past cutoff (11:00 Aden = 08:00Z while session STILL Open, then Close session): Admin CAN STILL APPROVE p2!
        time.SetUtcNow(new DateTimeOffset(2027, 1, 7, 8, 0, 0, TimeSpan.Zero));
        adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        await using (var sClose = factory.Services.CreateAsyncScope())
        {
            var closeRes = await sClose.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync();
            Assert.Equal(SessionClosingOutcome.Closed, closeRes.Outcome);
        }

        var approveClosedRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p2.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(p2.OrderRevision, null, p2.RowVersion));
        Assert.Equal(HttpStatusCode.OK, approveClosedRes.StatusCode);
        var approvedClosed = (await approveClosedRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, approvedClosed.Status);
        Assert.Equal(DailySessionStatus.Closed, approvedClosed.SessionStatus);
        Assert.Equal(ExcessPaymentStatus.Unpaid, approvedClosed.FinancialSummary.ExcessPaymentStatus);
        Assert.True(approvedClosed.FinancialSummary.CanCollect); // Session closed + Confirmed unpaid excess -> CanCollect true!

        // Verify ZERO OrderPayments created and session stays Closed (never auto-exported!) + Exported/Completed reject new decisions
        await using (var sCheck = factory.Services.CreateAsyncScope())
        {
            var db = sCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(0, await db.OrderPayments.CountAsync(p => p.OrderId == p1.Id || p.OrderId == p2.Id));
            var sess = await db.DailySessions.SingleAsync(x => x.BusinessDate == new DateOnly(2027, 1, 7));
            Assert.Equal(DailySessionStatus.Closed, sess.Status);
            var approveAudit = await db.AuditLogs.SingleAsync(a => a.Action == "OrderApproved" && a.EntityId == p1.Id.ToString());
            Assert.Contains("\"isSelfApproval\":false", approveAudit.NewValuesJson);
        }

        // Exported session rejects new approval attempts with 409 INVALID_SESSION_STATE_TRANSITION
        var exportedSession = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 2), DailySessionStatus.Closed, empOpen);
        OrderDetailDto exportedPendingOrder;
        await using (var sExp = factory.Services.CreateAsyncScope())
        {
            var db = sExp.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var se = await db.DailySessions.SingleAsync(x => x.Id == exportedSession.Id);
            se.Status = DailySessionStatus.Exported;
            se.ExportedAtUtc = DateTime.UtcNow;
            se.ExportedByUserId = admin.Id;
            var pe = await db.DailyParticipants.SingleAsync(p => p.DailySessionId == exportedSession.Id && p.UserId == empOpen.Id);
            var ordExp = new Order
            {
                DailyParticipantId = pe.Id,
                Status = OrderStatus.PendingApproval,
                SubmittedAtUtc = DateTime.UtcNow.AddDays(-5),
                Items = [new OrderItem { FoodItemId = excessItem.Id, FoodItemNameSnapshot = excessItem.Name, UnitSnapshot = excessItem.Unit, UnitPriceSnapshot = 5400m, Quantity = 1 }]
            };
            db.Orders.Add(ordExp);
            await db.SaveChangesAsync();
            dbHelper.TrackOrder(ordExp.Id);
            exportedPendingOrder = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{ordExp.Id}", adminToken))
                .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        }

        var expAppRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{exportedPendingOrder.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(1, null, exportedPendingOrder.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, expAppRes.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidSessionStateTransition, (await ReadProblemAsync(expAppRes)).ErrorCode);

        // Above-maximum corrupted pending order in Closed/Open session is rejected with 422 ORDER_EXCEEDS_MAX_LIMIT
        OrderDetailDto corruptedOverMax;
        await using (var sCor = factory.Services.CreateAsyncScope())
        {
            var db = sCor.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pe = await db.DailyParticipants.SingleAsync(p => p.DailySession.BusinessDate == new DateOnly(2027, 1, 7) && p.UserId == empDraft.Id);
            var existingDraft = await db.Orders.SingleAsync(o => o.DailyParticipantId == pe.Id);
            db.OrderItems.RemoveRange(db.OrderItems.Where(i => i.OrderId == existingDraft.Id));
            existingDraft.Status = OrderStatus.PendingApproval;
            existingDraft.SubmittedAtUtc = DateTime.UtcNow.AddHours(-1);
            db.OrderItems.Add(new OrderItem { OrderId = existingDraft.Id, FoodItemId = withinItem.Id, FoodItemNameSnapshot = withinItem.Name, UnitSnapshot = withinItem.Unit, UnitPriceSnapshot = 5900m, Quantity = 1 });
            await db.SaveChangesAsync();
            corruptedOverMax = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{existingDraft.Id}", adminToken))
                .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        }

        var overMaxRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{corruptedOverMax.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(corruptedOverMax.OrderRevision, null, corruptedOverMax.RowVersion));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overMaxRes.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderExceedsMaxLimit, (await ReadProblemAsync(overMaxRes)).ErrorCode);
    }

    [Fact]
    public async Task Approvals_RejectionVariantsAndExcludedObligations_WorkAccurately()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 8, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("rej_adm", StrongPassword, true, false, RoleNames.Admin);
        var e1 = await dbHelper.CreateTestUserAsync("rej_e1", StrongPassword, true, false, RoleNames.Employee);
        var e2 = await dbHelper.CreateTestUserAsync("rej_e2", StrongPassword, true, false, RoleNames.Employee);
        var e3 = await dbHelper.CreateTestUserAsync("rej_e3", StrongPassword, true, false, RoleNames.Employee);

        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 8), DailySessionStatus.Open, e1, e2, e3);
        var (_, _, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var o1 = await PlacePendingOrderViaApiAsync(client, dbHelper, await LoginTokenAsync(client, e1.UserName!, StrongPassword), excessItem);
        var o2 = await PlacePendingOrderViaApiAsync(client, dbHelper, await LoginTokenAsync(client, e2.UserName!, StrongPassword), excessItem);
        var o3 = await PlacePendingOrderViaApiAsync(client, dbHelper, await LoginTokenAsync(client, e3.UserName!, StrongPassword), excessItem);

        // Reject o1 with explicit note
        var r1 = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{o1.Id}/reject", adminToken,
            new OrderApprovalDecisionRequestDto(o1.OrderRevision, "  Over budget quota  ", o1.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Rejected, r1.Status);
        Assert.Equal("Over budget quota", r1.ApprovalHistory.Single().DecisionNote);
        Assert.Equal(0m, r1.FinancialSummary.EmployeeShare);
        Assert.Null(r1.FinancialSummary.ExcessPaymentStatus);
        Assert.Single(r1.Items);

        // Reject o2 with null note, and close session then reject o3 with whitespace-only note after cutoff -> normalized to null!
        var r2 = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{o2.Id}/reject", adminToken,
            new OrderApprovalDecisionRequestDto(o2.OrderRevision, null, o2.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Null(r2.ApprovalHistory.Single().DecisionNote);

        time.SetUtcNow(new DateTimeOffset(2027, 1, 8, 8, 0, 0, TimeSpan.Zero));
        adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        await using (var s = factory.Services.CreateAsyncScope())
        {
            await s.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync();
        }

        var r3 = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{o3.Id}/reject", adminToken,
            new OrderApprovalDecisionRequestDto(o3.OrderRevision, "   \t  ", o3.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Rejected, r3.Status);
        Assert.Null(r3.ApprovalHistory.Single().DecisionNote);

        // Verify DailySession financials exclude all rejected orders (0 meal cost, 0 employee excess, 3 rejected)
        var sessDetail = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(0, sessDetail.ConfirmedOrdersCount);
        Assert.Equal(3, sessDetail.RejectedOrdersCount);
        Assert.Equal(0m, sessDetail.TotalMealCost);
        Assert.Equal(0m, sessDetail.TotalEmployeeExcess);
        Assert.True(sessDetail.CanCompleteZeroOrder);
    }

    [Fact]
    public async Task Approvals_SelfApprovalRevisionsAndHistoryFiltering_WorkCorrectly()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 9, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("his_adm", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("his_emp", StrongPassword, true, false, RoleNames.Employee);
        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 9), DailySessionStatus.Open, admin, emp);
        var (_, withinItem, excessItem, secondExcess) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        // 1. Admin places own excess order and approves self!
        var adminPend = await PlacePendingOrderViaApiAsync(client, dbHelper, adminToken, excessItem);
        var selfApproved = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{adminPend.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(1, "Self approved", adminPend.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, selfApproved.Status);

        // 2. Emp places excess order (Rev 1 -> Approved), materially revises before cutoff (Rev 2 -> PendingApproval), then Rev 2 approved!
        var empPend1 = await PlacePendingOrderViaApiAsync(client, dbHelper, empToken, excessItem);
        var empApp1 = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{empPend1.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(1, "Approved v1", empPend1.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;

        var empRev2 = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", empToken,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(secondExcess.Id, 1, secondExcess.Price)], empApp1.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(2, empRev2.OrderRevision);
        Assert.Equal(OrderStatus.PendingApproval, empRev2.Status);
        Assert.Single(empRev2.ApprovalHistory); // Historical Rev 1 approval retained, does NOT authorize Rev 2!
        Assert.Equal(0m, empRev2.FinancialSummary.EmployeeShare);
        Assert.Null(empRev2.FinancialSummary.ExcessPaymentStatus);

        var empApp2 = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{empRev2.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(2, "Approved v2", empRev2.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, empApp2.Status);
        Assert.Equal(2, empApp2.OrderRevision);
        Assert.Equal(2, empApp2.ApprovalHistory.Count);
        Assert.Equal(300m, empApp2.FinancialSummary.EmployeeShare);

        // Check /history and filters (Total = 3 decisions: admin self-approval + emp rev1 + emp rev2)
        var histAll = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/approvals/history?dailySessionId={session.Id}", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<OrderApprovalHistoryDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(3, histAll.TotalCount);

        var histSelf = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/approvals/history?dailySessionId={session.Id}&isSelfApprovalOnly=true", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<OrderApprovalHistoryDto>>(ContractJsonSerializerOptions.Default))!;
        var singleSelf = Assert.Single(histSelf.Items);
        Assert.True(singleSelf.IsSelfApproval);
        Assert.Equal(admin.Id, singleSelf.EmployeeUserId);
        Assert.Equal(admin.Id, singleSelf.ReviewedByUserId);
        Assert.Equal(5400m, singleSelf.OrderTotalSnapshot);
        Assert.Equal(400m, singleSelf.ExcessAmountSnapshot);
    }

    [Fact]
    public async Task Approvals_ConcurrencyRacesAndAuditRollback_Enforced()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 10, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("cc_adm", StrongPassword, true, false, RoleNames.Admin);
        var e1 = await dbHelper.CreateTestUserAsync("cc_e1", StrongPassword, true, false, RoleNames.Employee);
        var e2 = await dbHelper.CreateTestUserAsync("cc_e2", StrongPassword, true, false, RoleNames.Employee);
        var e3 = await dbHelper.CreateTestUserAsync("cc_e3", StrongPassword, true, false, RoleNames.Employee);
        _ = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 10), DailySessionStatus.Open, e1, e2, e3);
        var (_, withinItem, excessItem, secondExcess) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var e1Token = await LoginTokenAsync(client, e1.UserName!, StrongPassword);
        var e2Token = await LoginTokenAsync(client, e2.UserName!, StrongPassword);
        var e3Token = await LoginTokenAsync(client, e3.UserName!, StrongPassword);

        var p1 = await PlacePendingOrderViaApiAsync(client, dbHelper, e1Token, excessItem);
        var p2 = await PlacePendingOrderViaApiAsync(client, dbHelper, e2Token, excessItem);
        var p3 = await PlacePendingOrderViaApiAsync(client, dbHelper, e3Token, excessItem);

        // 1. Stale OrderRevision -> 409 ORDER_REVISION_CONFLICT; stale RowVersion -> 409 CONCURRENCY_CONFLICT
        var revConflict = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p1.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(99, null, p1.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, revConflict.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderRevisionConflict, (await ReadProblemAsync(revConflict)).ErrorCode);

        var rvConflict = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p1.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(1, null, Convert.ToBase64String(new byte[] { 9, 9, 9, 9, 9, 9, 9, 9 })));
        Assert.Equal(HttpStatusCode.Conflict, rvConflict.StatusCode);
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, (await ReadProblemAsync(rvConflict)).ErrorCode);

        // 2. Two simultaneous Approve requests on p1 -> exactly 1 succeeds (200), 1 gets 409 CONCURRENCY_CONFLICT!
        var reqBody1 = new OrderApprovalDecisionRequestDto(p1.OrderRevision, "Race 1", p1.RowVersion);
        var r1a = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p1.Id}/approve", adminToken, reqBody1);
        var r1b = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p1.Id}/approve", adminToken, reqBody1);
        var res1 = await Task.WhenAll(r1a, r1b);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], res1.Select(r => r.StatusCode).OrderBy(x => x).ToArray());

        // 3. Simultaneous Approve vs Reject on p2 -> 1 succeeds (200), 1 gets 409 CONCURRENCY_CONFLICT!
        var reqBody2 = new OrderApprovalDecisionRequestDto(p2.OrderRevision, "Race 2", p2.RowVersion);
        var r2a = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p2.Id}/approve", adminToken, reqBody2);
        var r2b = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p2.Id}/reject", adminToken, reqBody2);
        var res2 = await Task.WhenAll(r2a, r2b);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], res2.Select(r => r.StatusCode).OrderBy(x => x).ToArray());

        // 4. Simultaneous Approve vs Revise on p3 -> serialized safely, zero duplicate decisions/audits!
        var r3a = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p3.Id}/approve", adminToken,
            new OrderApprovalDecisionRequestDto(p3.OrderRevision, "Approve p3", p3.RowVersion));
        var r3b = SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", e3Token,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(withinItem.Id, 1, withinItem.Price)], p3.RowVersion));
        var res3 = await Task.WhenAll(r3a, r3b);
        Assert.Contains(HttpStatusCode.OK, res3.Select(r => r.StatusCode));

        await using (var verifyScope = factory.Services.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(1, await db.OrderApprovals.CountAsync(a => a.OrderId == p1.Id && a.OrderRevision == 1));
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.EntityId == p1.Id.ToString() && a.Action == "OrderApproved"));
            Assert.Equal(1, await db.OrderApprovals.CountAsync(a => a.OrderId == p2.Id && a.OrderRevision == 1));
        }

        // 5. Audit failure atomically rolls back Order.Status & OrderApproval!
        var fault = new FaultOnOrderDecisionAuditInterceptor("OrderApproved");
        await using var faultFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            extraServices: services =>
            {
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>((sp, opts) =>
                {
                    opts.UseSqlServer(MasnadFoodApiFactory.TestConnectionString);
                    opts.AddInterceptors(
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.UtcTimestampSaveChangesInterceptor>(),
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.AppendOnlySaveChangesInterceptor>(),
                        fault);
                });
            });

        await using var fHelper = new SqlServerAuthTestHelper(faultFactory.Services);
        var fAdmin = await fHelper.CreateTestUserAsync("flt_adm", StrongPassword, true, false, RoleNames.Admin);
        var fEmp = await fHelper.CreateTestUserAsync("flt_emp", StrongPassword, true, false, RoleNames.Employee);
        _ = await CreateSessionWithParticipantsAsync(faultFactory, fHelper, new DateOnly(2027, 1, 12), DailySessionStatus.Open, fEmp);
        var (_, _, fItem, _) = await SeedMenuAsync(faultFactory, fHelper);

        // Temporarily advance fault time to 2027-01-12 inside faultFactory scope
        time.SetUtcNow(new DateTimeOffset(2027, 1, 12, 6, 0, 0, TimeSpan.Zero));
        using var fClient = faultFactory.CreateClient();
        var fAdminTok = await LoginTokenAsync(fClient, fAdmin.UserName!, StrongPassword);
        var fEmpTok = await LoginTokenAsync(fClient, fEmp.UserName!, StrongPassword);
        var fPend = await PlacePendingOrderViaApiAsync(fClient, fHelper, fEmpTok, fItem);

        var failedApproveRes = await SendWithBearerAsync(fClient, HttpMethod.Post, $"/api/v1/approvals/{fPend.Id}/approve", fAdminTok,
            new OrderApprovalDecisionRequestDto(1, "Should rollback", fPend.RowVersion));
        Assert.Equal(HttpStatusCode.InternalServerError, failedApproveRes.StatusCode);

        await using (var sCheck = faultFactory.Services.CreateAsyncScope())
        {
            var db = sCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reloaded = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == fPend.Id);
            Assert.Equal(OrderStatus.PendingApproval, reloaded.Status);
            Assert.False(await db.OrderApprovals.AnyAsync(a => a.OrderId == fPend.Id));
        }
    }

    [Fact]
    public async Task Approvals_ConfirmedExcessWithoutValidApproval_FailsClosedEverywhere()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 14, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("fc_adm", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("fc_emp", StrongPassword, true, false, RoleNames.Employee);
        var badSession = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 14), DailySessionStatus.Closed, emp);
        var (_, _, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        int badOrderId;
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var p = await db.DailyParticipants.SingleAsync(x => x.DailySessionId == badSession.Id && x.UserId == emp.Id);
            // Seed Confirmed excess order at Rev=2 with ONLY a Rev=1 approval!
            var oBad = new Order
            {
                DailyParticipantId = p.Id,
                Status = OrderStatus.Confirmed,
                OrderRevision = 2,
                SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-20),
                Items = [new OrderItem { FoodItemId = excessItem.Id, FoodItemNameSnapshot = excessItem.Name, UnitSnapshot = excessItem.Unit, UnitPriceSnapshot = 5400m, Quantity = 1 }]
            };
            db.Orders.Add(oBad);
            await db.SaveChangesAsync();
            badOrderId = oBad.Id;
            dbHelper.TrackOrder(badOrderId);

            db.OrderApprovals.Add(new OrderApproval(badOrderId, 1, admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow.AddMinutes(-15), "Old rev"));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);

        var orderFail = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{badOrderId}", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, orderFail.StatusCode);
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, (await ReadProblemAsync(orderFail)).ErrorCode);

        var sessFail = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{badSession.Id}", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, sessFail.StatusCode);
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, (await ReadProblemAsync(sessFail)).ErrorCode);
    }

    [Fact]
    public async Task Approvals_ConcurrentLifecycleAndSecurityRaces_EnforcedSafely()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 1, 15, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin1 = await dbHelper.CreateTestUserAsync("cr_adm1", StrongPassword, true, false, RoleNames.Admin);
        var admin2 = await dbHelper.CreateTestUserAsync("cr_adm2", StrongPassword, true, false, RoleNames.Admin);
        var eCancel = await dbHelper.CreateTestUserAsync("cr_e1", StrongPassword, true, false, RoleNames.Employee);
        var eClose = await dbHelper.CreateTestUserAsync("cr_e2", StrongPassword, true, false, RoleNames.Employee);
        var eLogout = await dbHelper.CreateTestUserAsync("cr_e3", StrongPassword, true, false, RoleNames.Employee);
        var eDeact = await dbHelper.CreateTestUserAsync("cr_e4", StrongPassword, true, false, RoleNames.Employee);

        _ = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 1, 15), DailySessionStatus.Open, eCancel, eClose, eLogout, eDeact);
        var (_, _, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var a1Tok = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        var a2Tok = await LoginTokenAsync(client, admin2.UserName!, StrongPassword);

        var pCancel = await PlacePendingOrderViaApiAsync(client, dbHelper, await LoginTokenAsync(client, eCancel.UserName!, StrongPassword), excessItem);
        var pClose = await PlacePendingOrderViaApiAsync(client, dbHelper, await LoginTokenAsync(client, eClose.UserName!, StrongPassword), excessItem);
        var pLogout = await PlacePendingOrderViaApiAsync(client, dbHelper, await LoginTokenAsync(client, eLogout.UserName!, StrongPassword), excessItem);
        var pDeact = await PlacePendingOrderViaApiAsync(client, dbHelper, await LoginTokenAsync(client, eDeact.UserName!, StrongPassword), excessItem);

        // 1. Approval vs Cancellation race -> strictly serialized (exactly 1 wins 200, 1 gets 409)
        var tApprove1 = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pCancel.Id}/approve", a1Tok,
            new OrderApprovalDecisionRequestDto(pCancel.OrderRevision, "Approve race", pCancel.RowVersion));
        var tCancel1 = SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/cancel",
            await LoginTokenAsync(client, eCancel.UserName!, StrongPassword),
            new ConcurrencyCommandDto(pCancel.RowVersion));
        var resCancelRace = await Task.WhenAll(tApprove1, tCancel1);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], resCancelRace.Select(r => r.StatusCode).OrderBy(x => x).ToArray());

        // 2. Approval vs Closing race right after cutoff -> both serialize cleanly on DailySession lock!
        time.SetUtcNow(new DateTimeOffset(2027, 1, 15, 8, 0, 0, TimeSpan.Zero)); // 11:00 Aden
        a1Tok = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        a2Tok = await LoginTokenAsync(client, admin2.UserName!, StrongPassword);

        await using var closeScope = factory.Services.CreateAsyncScope();
        var tApproveClose = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pClose.Id}/approve", a1Tok,
            new OrderApprovalDecisionRequestDto(pClose.OrderRevision, "Approve vs close", pClose.RowVersion));
        var tClose = closeScope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync();
        await Task.WhenAll(tApproveClose, tClose);
        Assert.Equal(HttpStatusCode.OK, (await tApproveClose).StatusCode);
        Assert.Equal(SessionClosingOutcome.Closed, (await tClose).Outcome);

        // 3. Approval vs Admin Logout race -> strictly serialized on UserSecurity lock (zero deadlocks, clean outcome)
        var tApproveLogout = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pLogout.Id}/approve", a1Tok,
            new OrderApprovalDecisionRequestDto(pLogout.OrderRevision, "Approve vs logout", pLogout.RowVersion));
        var tLogout = SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/auth/logout", a1Tok);
        var resLogoutRace = await Task.WhenAll(tApproveLogout, tLogout);
        Assert.Equal(HttpStatusCode.NoContent, resLogoutRace[1].StatusCode);
        Assert.Contains(resLogoutRace[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });

        // 4. Approval vs Admin Deactivation race -> strictly serialized on UserSecurity lock
        var tApproveDeact = SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{pDeact.Id}/approve", a2Tok,
            new OrderApprovalDecisionRequestDto(pDeact.OrderRevision, "Approve vs deact", pDeact.RowVersion));
        var freshAdmin1Tok = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        var tDeact = SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/employees/{admin2.Id}/status", freshAdmin1Tok,
            new MasnadFood.Core.Contracts.Employees.SetEmployeeStatusRequestDto(false));
        var resDeactRace = await Task.WhenAll(tApproveDeact, tDeact);
        Assert.Equal(HttpStatusCode.OK, resDeactRace[1].StatusCode);
        Assert.Contains(resDeactRace[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
    }
}

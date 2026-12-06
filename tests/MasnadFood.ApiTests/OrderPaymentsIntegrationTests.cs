using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class OrderPaymentsIntegrationTests
{
    private const string StrongPassword = "StrongPass!2026";

    private sealed class FaultOnPaymentAuditInterceptor(string blockedAction) : SaveChangesInterceptor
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
        var cat = new FoodCategory { Name = $"PayCat_{suffix}", IsActive = true };
        db.FoodCategories.Add(cat);
        await db.SaveChangesAsync();
        dbHelper.TrackCategory(cat.Id);

        var withinItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"PayWithin_{suffix}", Unit = "Plate", Price = 5000m, IsAvailable = true };
        var excessItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"PayExcess_{suffix}", Unit = "Plate", Price = 5400m, IsAvailable = true };
        var secondExcess = new FoodItem { FoodCategoryId = cat.Id, Name = $"PayExcess2_{suffix}", Unit = "Plate", Price = 5300m, IsAvailable = true };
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

    private static async Task<OrderDetailDto> CreateSubmittedOrderAsync(
        HttpClient client,
        SqlServerAuthTestHelper dbHelper,
        string employeeToken,
        FoodItem item)
    {
        var putRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            employeeToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(item.Id, 1, item.Price)], null));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var draft = (await putRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        var subRes = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/orders/my-today/submit",
            employeeToken,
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

    private static async Task TransitionSessionStatusAsync(
        MasnadFoodApiFactory factory,
        int sessionId,
        DailySessionStatus newStatus,
        Guid? actorId = null,
        decimal? deliveryFee = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var session = await db.DailySessions.SingleAsync(s => s.Id == sessionId);
        var now = DateTime.UtcNow;

        session.Status = newStatus;
        if (newStatus is DailySessionStatus.Closed or DailySessionStatus.Exported or DailySessionStatus.Completed)
        {
            session.ClosedAtUtc ??= now.AddMinutes(-5);
        }

        if (newStatus is DailySessionStatus.Exported or DailySessionStatus.Completed)
        {
            session.ExportedAtUtc ??= now.AddMinutes(-2);
            session.ExportedByUserId ??= actorId;
        }

        if (newStatus == DailySessionStatus.Completed)
        {
            session.DeliveryFee = deliveryFee ?? 1000m;
            session.CompletedAtUtc = now;
            session.CompletedByUserId = actorId;
        }

        session.UpdatedAtUtc = now;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Payments_AuthorizationAndSecurityInvariants_EnforcedAcrossAllFourEndpoints()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 2, 1, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("pay_adm1", StrongPassword, true, false, RoleNames.Admin);
        var tempAdmin = await dbHelper.CreateTestUserAsync("pay_tmp1", StrongPassword, true, true, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("pay_emp1", StrongPassword, true, false, RoleNames.Employee);
        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 2, 1), DailySessionStatus.Open, emp);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var tempToken = await LoginTokenAsync(client, tempAdmin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        var collectPayload = new CollectOrderExcessRequestDto(Guid.NewGuid(), 1, Convert.ToBase64String([1, 2, 3, 4, 5, 6, 7, 8]), "cash");
        var reversePayload = new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "mistake");

        // Anonymous -> 401 on all 4 endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/v1/daily-sessions/{session.Id}/collections")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/orders/1/collection", collectPayload, ContractJsonSerializerOptions.Default)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/order-payments/1/reverse", reversePayload, ContractJsonSerializerOptions.Default)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/order-payments")).StatusCode);

        // Active Employee -> 403 on all 4 endpoints
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/collections", empToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/1/collection", empToken, collectPayload)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/order-payments/1/reverse", empToken, reversePayload)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/order-payments", empToken)).StatusCode);

        // MustChangePassword Admin -> 403 PASSWORD_CHANGE_REQUIRED
        var tmpRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/collections", tempToken);
        Assert.Equal(HttpStatusCode.Forbidden, tmpRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthPasswordChangeRequired, (await ReadProblemAsync(tmpRes)).ErrorCode);

        // Sanity: clean Admin succeeds on collections and history queries
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/collections", adminToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/order-payments", adminToken)).StatusCode);
    }

    [Fact]
    public async Task CollectOrderExcess_EnforcesEligibilityWindowStatusValidationAndLedgerSafety()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 2, 2, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("col_adm", StrongPassword, true, false, RoleNames.Admin);
        var empExcess = await dbHelper.CreateTestUserAsync("col_emp1", StrongPassword, true, false, RoleNames.Employee);
        var empWithin = await dbHelper.CreateTestUserAsync("col_emp2", StrongPassword, true, false, RoleNames.Employee);
        var empDraft = await dbHelper.CreateTestUserAsync("col_emp3", StrongPassword, true, false, RoleNames.Employee);

        var session = await CreateSessionWithParticipantsAsync(
            factory, dbHelper, new DateOnly(2027, 2, 2), DailySessionStatus.Open, empExcess, empWithin, empDraft);
        var (_, withinItem, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empExcessToken = await LoginTokenAsync(client, empExcess.UserName!, StrongPassword);
        var empWithinToken = await LoginTokenAsync(client, empWithin.UserName!, StrongPassword);
        var empDraftToken = await LoginTokenAsync(client, empDraft.UserName!, StrongPassword);

        var pending = await CreateSubmittedOrderAsync(client, dbHelper, empExcessToken, excessItem);
        var approved = await ApproveOrderAsync(client, adminToken, pending, "Approved for collection test");
        var withinOrder = await CreateSubmittedOrderAsync(client, dbHelper, empWithinToken, withinItem);

        // Draft order
        var draftRes = await SendWithBearerAsync(
            client, HttpMethod.Put, "/api/v1/orders/my-today", empDraftToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(excessItem.Id, 1, excessItem.Price)], null));
        Assert.Equal(HttpStatusCode.OK, draftRes.StatusCode);
        var draftOrder = (await draftRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draftOrder.Id);

        // Non-existent order -> 404
        var notFound = await SendWithBearerAsync(
            client, HttpMethod.Post, "/api/v1/orders/999999/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), 1, approved.RowVersion, null));
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        // Malformed empty OperationId -> 400
        var badGuid = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.Empty, approved.OrderRevision, approved.RowVersion, null));
        Assert.Equal(HttpStatusCode.BadRequest, badGuid.StatusCode);

        // Overdue Open session (advance clock past ClosingTime 10:50 local = 07:50 UTC) -> still Open => 409 COLLECTION_WINDOW_NOT_ENDED
        time.SetUtcNow(new DateTimeOffset(2027, 2, 2, 8, 5, 0, TimeSpan.Zero));
        var openRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, approved.RowVersion, "too early"));
        Assert.Equal(HttpStatusCode.Conflict, openRes.StatusCode);
        Assert.Equal(ApiErrorCodes.CollectionWindowNotEnded, (await ReadProblemAsync(openRes)).ErrorCode);

        // Scheduled session -> 409 INVALID_SESSION_STATE_TRANSITION
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Scheduled);
        var schedRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, approved.RowVersion, null));
        Assert.Equal(HttpStatusCode.Conflict, schedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidSessionStateTransition, (await ReadProblemAsync(schedRes)).ErrorCode);

        // Transition to Closed after window ended
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Closed);

        // Wrong ExpectedOrderRevision -> 409 ORDER_REVISION_CONFLICT
        var revRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), 99, approved.RowVersion, null));
        Assert.Equal(HttpStatusCode.Conflict, revRes.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderRevisionConflict, (await ReadProblemAsync(revRes)).ErrorCode);

        // Stale OrderRowVersion -> 409 CONCURRENCY_CONFLICT
        var staleRv = Convert.ToBase64String([0, 0, 0, 0, 0, 0, 0, 1]);
        var rvRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, staleRv, null));
        Assert.Equal(HttpStatusCode.Conflict, rvRes.StatusCode);
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, (await ReadProblemAsync(rvRes)).ErrorCode);

        // Non-Confirmed order -> 409 ORDER_NOT_CONFIRMED_FOR_COLLECTION
        var draftCol = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{draftOrder.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), draftOrder.OrderRevision, draftOrder.RowVersion, null));
        Assert.Equal(HttpStatusCode.Conflict, draftCol.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderNotConfirmedForCollection, (await ReadProblemAsync(draftCol)).ErrorCode);

        // Confirmed order with zero excess -> 409 ORDER_HAS_NO_EXCESS
        var zeroCol = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{withinOrder.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), withinOrder.OrderRevision, withinOrder.RowVersion, null));
        Assert.Equal(HttpStatusCode.Conflict, zeroCol.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderHasNoExcess, (await ReadProblemAsync(zeroCol)).ErrorCode);

        // Transition to Exported and perform valid collection with whitespace-trimmed note
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Exported, admin.Id);
        // Reload order RowVersion via GET /orders/{id} because TransitionSessionStatus did not mutate Orders, keeping RowVersion valid
        var opId1 = Guid.NewGuid();
        var colOk = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(opId1, approved.OrderRevision, approved.RowVersion, "  Received desk cash  "));
        Assert.Equal(HttpStatusCode.OK, colOk.StatusCode);

        var colResult = (await colOk.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;
        Assert.False(colResult.IsIdempotentRetry);
        Assert.Equal(approved.Id, colResult.OrderId);
        Assert.Equal(ExcessPaymentStatus.Paid, colResult.CurrentPaymentStatus);
        Assert.Equal(5000m, colResult.CompanyShare);
        Assert.Equal(400m, colResult.EmployeeShare);
        Assert.Equal(400m, colResult.CollectedExcessAmount);
        Assert.Equal(0m, colResult.OutstandingExcessAmount);
        Assert.False(colResult.CanCollect);
        Assert.True(colResult.CanReverse);
        Assert.Equal(PaymentTransactionType.Collection, colResult.Transaction.TransactionType);
        Assert.Equal(400m, colResult.Transaction.Amount);
        Assert.Equal(admin.Id, colResult.Transaction.PerformedByUserId);
        Assert.Equal("Received desk cash", colResult.Transaction.Note);
        Assert.False(colResult.Transaction.IsReversed);
        Assert.True(colResult.Transaction.CanReverse);
        Assert.NotNull(colResult.CollectedAtUtc);

        // Order RowVersion changed, and second collection with FRESH RowVersion & NEW OperationId -> 409 EXCESS_ALREADY_COLLECTED
        var freshDetail = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{approved.Id}", adminToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.NotEqual(approved.RowVersion, freshDetail.RowVersion);

        var secondCol = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, freshDetail.RowVersion, "duplicate"));
        Assert.Equal(HttpStatusCode.Conflict, secondCol.StatusCode);
        Assert.Equal(ApiErrorCodes.ExcessAlreadyCollected, (await ReadProblemAsync(secondCol)).ErrorCode);

        // Completed session rejects new collection -> 409 INVALID_SESSION_STATE_TRANSITION
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Completed, admin.Id, 1500m);
        var compCol = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{withinOrder.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), withinOrder.OrderRevision, withinOrder.RowVersion, null));
        Assert.Equal(HttpStatusCode.Conflict, compCol.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidSessionStateTransition, (await ReadProblemAsync(compCol)).ErrorCode);

        // Verify AuditLog recorded OrderExcessCollected
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await db.AuditLogs.AnyAsync(a =>
            a.EntityType == nameof(OrderPayment)
            && a.EntityId == colResult.Transaction.Id.ToString()
            && a.Action == "OrderExcessCollected"));
    }

    [Fact]
    public async Task ReverseAndRecollect_EnforcesReversalRules_UpdatesLedger_AndRollsBackOnAuditFault()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 2, 3, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("rev_adm", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("rev_emp", StrongPassword, true, false, RoleNames.Employee);
        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 2, 3), DailySessionStatus.Open, emp);
        var (_, _, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        var pending = await CreateSubmittedOrderAsync(client, dbHelper, empToken, excessItem);
        var approved = await ApproveOrderAsync(client, adminToken, pending);

        time.SetUtcNow(new DateTimeOffset(2027, 2, 3, 8, 5, 0, TimeSpan.Zero));
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Closed);

        // First collection succeeds
        var c1Res = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, approved.RowVersion, "   "));
        Assert.Equal(HttpStatusCode.OK, c1Res.StatusCode);
        var c1 = (await c1Res.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Null(c1.Transaction.Note); // whitespace-only normalized to null

        // Non-existent payment -> 404 PAYMENT_NOT_FOUND
        var nfRes = await SendWithBearerAsync(
            client, HttpMethod.Post, "/api/v1/order-payments/999999/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "wrong"));
        Assert.Equal(HttpStatusCode.NotFound, nfRes.StatusCode);
        Assert.Equal(ApiErrorCodes.PaymentNotFound, (await ReadProblemAsync(nfRes)).ErrorCode);

        // Blank reason -> 400
        var blankRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{c1.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "   "));
        Assert.Equal(HttpStatusCode.BadRequest, blankRes.StatusCode);

        // Completed session rejects reversal -> 409 REVERSAL_BLOCKED_AFTER_COMPLETION
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Completed, admin.Id, 1200m);
        var compRev = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{c1.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "late mistake"));
        Assert.Equal(HttpStatusCode.Conflict, compRev.StatusCode);
        Assert.Equal(ApiErrorCodes.ReversalBlockedAfterCompletion, (await ReadProblemAsync(compRev)).ErrorCode);

        // Exported session allows reversal
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Exported, admin.Id);
        time.Advance(TimeSpan.FromMinutes(3));
        var revRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{c1.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "  Collected from wrong employee  "));
        Assert.Equal(HttpStatusCode.OK, revRes.StatusCode);
        var revDto = (await revRes.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

        Assert.False(revDto.IsIdempotentRetry);
        Assert.Equal(PaymentTransactionType.Reversal, revDto.Transaction.TransactionType);
        Assert.Equal(c1.Transaction.Id, revDto.Transaction.ReversedPaymentId);
        Assert.Equal("Collected from wrong employee", revDto.Transaction.Note);
        Assert.Equal(400m, revDto.Transaction.Amount);
        Assert.Equal(ExcessPaymentStatus.Unpaid, revDto.CurrentPaymentStatus);
        Assert.Equal(0m, revDto.CollectedExcessAmount);
        Assert.Equal(400m, revDto.OutstandingExcessAmount);
        Assert.Null(revDto.CollectedAtUtc);
        Assert.True(revDto.CanCollect);
        Assert.False(revDto.CanReverse);

        // Reversing already-reversed collection -> 409 PAYMENT_ALREADY_REVERSED
        var dupRev = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{c1.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "second try"));
        Assert.Equal(HttpStatusCode.Conflict, dupRev.StatusCode);
        Assert.Equal(ApiErrorCodes.PaymentAlreadyReversed, (await ReadProblemAsync(dupRev)).ErrorCode);

        // Reversing a reversal transaction -> 409 PAYMENT_NOT_COLLECTION_TRANSACTION
        var revOfRev = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{revDto.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "reverse the reversal"));
        Assert.Equal(HttpStatusCode.Conflict, revOfRev.StatusCode);
        Assert.Equal(ApiErrorCodes.PaymentNotCollectionTransaction, (await ReadProblemAsync(revOfRev)).ErrorCode);

        // Faulting audit on Collection rolls back OrderPayment & RowVersion update atomically
        time.Advance(TimeSpan.FromMinutes(1));
        var preFaultDetail = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{approved.Id}", adminToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        var colFault = new FaultOnPaymentAuditInterceptor("OrderExcessCollected");
        await using (var collectFaultFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: services =>
            {
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>((sp, opts) =>
                {
                    opts.UseSqlServer(MasnadFoodApiFactory.TestConnectionString);
                    opts.AddInterceptors(
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.UtcTimestampSaveChangesInterceptor>(),
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.AppendOnlySaveChangesInterceptor>(),
                        colFault);
                });
            }))
        {
            using var collectFaultClient = collectFaultFactory.CreateClient();
            var faultCol = await SendWithBearerAsync(
                collectFaultClient, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
                new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, preFaultDetail.RowVersion, "should rollback collection"));
            Assert.Equal(HttpStatusCode.InternalServerError, faultCol.StatusCode);
        }

        // Recollection after reversal using fresh RowVersion -> succeeds!
        time.Advance(TimeSpan.FromMinutes(2));
        var freshDetail = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{approved.Id}", adminToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(preFaultDetail.RowVersion, freshDetail.RowVersion);

        var c2Res = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{approved.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), approved.OrderRevision, freshDetail.RowVersion, "Recollected properly"));
        Assert.Equal(HttpStatusCode.OK, c2Res.StatusCode);
        var c2 = (await c2Res.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

        Assert.Equal(ExcessPaymentStatus.Paid, c2.CurrentPaymentStatus);
        Assert.NotEqual(c1.Transaction.Id, c2.Transaction.Id);
        Assert.True(c2.CanReverse);

        // Verify AuditLog rollback on payment audit fault (using isolated fault factory against same MasnadFood_Test DB)
        var revFault = new FaultOnPaymentAuditInterceptor("OrderExcessCollectionReversed");
        await using var faultFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: services =>
            {
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>((sp, opts) =>
                {
                    opts.UseSqlServer(MasnadFoodApiFactory.TestConnectionString);
                    opts.AddInterceptors(
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.UtcTimestampSaveChangesInterceptor>(),
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.AppendOnlySaveChangesInterceptor>(),
                        revFault);
                });
            });
        using var faultClient = faultFactory.CreateClient();
        var faultRev = await SendWithBearerAsync(
            faultClient, HttpMethod.Post, $"/api/v1/order-payments/{c2.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "should rollback cleanly"));
        Assert.Equal(HttpStatusCode.InternalServerError, faultRev.StatusCode);

        // Also test collection rollback on audit fault against another unpaid order
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var paymentRows = await db.OrderPayments.Where(p => p.OrderId == approved.Id).OrderBy(p => p.Id).ToListAsync();
        Assert.Equal(3, paymentRows.Count); // C1, R1, C2 — faulted R2 rolled back!
    }

    [Fact]
    public async Task Payments_OperationIdIdempotencyAndConflictSemantics_PreserveHistoricalAndLiveState()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 2, 4, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin1 = await dbHelper.CreateTestUserAsync("idp_adm1", StrongPassword, true, false, RoleNames.Admin);
        var admin2 = await dbHelper.CreateTestUserAsync("idp_adm2", StrongPassword, true, false, RoleNames.Admin);
        var emp1 = await dbHelper.CreateTestUserAsync("idp_emp1", StrongPassword, true, false, RoleNames.Employee);
        var emp2 = await dbHelper.CreateTestUserAsync("idp_emp2", StrongPassword, true, false, RoleNames.Employee);

        var session1 = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 2, 4), DailySessionStatus.Open, emp1, emp2);
        var (_, _, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var admin1Token = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        var admin2Token = await LoginTokenAsync(client, admin2.UserName!, StrongPassword);
        var emp1Token = await LoginTokenAsync(client, emp1.UserName!, StrongPassword);
        var emp2Token = await LoginTokenAsync(client, emp2.UserName!, StrongPassword);

        var order1 = await ApproveOrderAsync(client, admin1Token, await CreateSubmittedOrderAsync(client, dbHelper, emp1Token, excessItem));
        var order2 = await ApproveOrderAsync(client, admin1Token, await CreateSubmittedOrderAsync(client, dbHelper, emp2Token, excessItem));

        time.SetUtcNow(new DateTimeOffset(2027, 2, 4, 8, 10, 0, TimeSpan.Zero));
        await TransitionSessionStatusAsync(factory, session1.Id, DailySessionStatus.Closed);

        var colOpId = Guid.NewGuid();
        var col1Res = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{order1.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(colOpId, order1.OrderRevision, order1.RowVersion, "First note"));
        Assert.Equal(HttpStatusCode.OK, col1Res.StatusCode);
        var col1 = (await col1Res.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

        // 1. Exact retry with SAME stale OrderRowVersion -> IsIdempotentRetry = true, Paid
        var retryStaleRv = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{order1.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(colOpId, order1.OrderRevision, order1.RowVersion, "  First note  "));
        Assert.Equal(HttpStatusCode.OK, retryStaleRv.StatusCode);
        var retry1 = (await retryStaleRv.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(retry1.IsIdempotentRetry);
        Assert.Equal(col1.Transaction.Id, retry1.Transaction.Id);
        Assert.Equal(ExcessPaymentStatus.Paid, retry1.CurrentPaymentStatus);

        // 2. Mismatches with same colOpId -> 409 OPERATION_ID_CONFLICT
        // Different admin
        var diffAdmin = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{order1.Id}/collection", admin2Token,
            new CollectOrderExcessRequestDto(colOpId, order1.OrderRevision, order1.RowVersion, "First note"));
        Assert.Equal(HttpStatusCode.Conflict, diffAdmin.StatusCode);
        Assert.Equal(ApiErrorCodes.OperationIdConflict, (await ReadProblemAsync(diffAdmin)).ErrorCode);

        // Different order
        var diffOrder = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{order2.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(colOpId, order2.OrderRevision, order2.RowVersion, "First note"));
        Assert.Equal(HttpStatusCode.Conflict, diffOrder.StatusCode);
        Assert.Equal(ApiErrorCodes.OperationIdConflict, (await ReadProblemAsync(diffOrder)).ErrorCode);

        // Different revision
        var diffRev = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{order1.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(colOpId, 99, order1.RowVersion, "First note"));
        Assert.Equal(HttpStatusCode.Conflict, diffRev.StatusCode);
        Assert.Equal(ApiErrorCodes.OperationIdConflict, (await ReadProblemAsync(diffRev)).ErrorCode);

        // Different note
        var diffNote = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{order1.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(colOpId, order1.OrderRevision, order1.RowVersion, "Changed note"));
        Assert.Equal(HttpStatusCode.Conflict, diffNote.StatusCode);
        Assert.Equal(ApiErrorCodes.OperationIdConflict, (await ReadProblemAsync(diffNote)).ErrorCode);

        // Reusing colOpId in a reversal request -> 409 OPERATION_ID_CONFLICT
        var crossType = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{col1.Transaction.Id}/reverse", admin1Token,
            new ReverseOrderPaymentRequestDto(colOpId, "reuse across type"));
        Assert.Equal(HttpStatusCode.Conflict, crossType.StatusCode);
        Assert.Equal(ApiErrorCodes.OperationIdConflict, (await ReadProblemAsync(crossType)).ErrorCode);

        // 3. Reverse col1, then replay colOpId -> STILL succeeds with IsIdempotentRetry = true, live status Unpaid, Transaction.IsReversed = true!
        time.Advance(TimeSpan.FromMinutes(1));
        var revOpId = Guid.NewGuid();
        var revRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{col1.Transaction.Id}/reverse", admin1Token,
            new ReverseOrderPaymentRequestDto(revOpId, "Reversal reason"));
        Assert.Equal(HttpStatusCode.OK, revRes.StatusCode);

        var replayAfterRev = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{order1.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(colOpId, order1.OrderRevision, order1.RowVersion, "First note"));
        Assert.Equal(HttpStatusCode.OK, replayAfterRev.StatusCode);
        var replayAfterRevDto = (await replayAfterRev.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(replayAfterRevDto.IsIdempotentRetry);
        Assert.Equal(col1.Transaction.Id, replayAfterRevDto.Transaction.Id);
        Assert.True(replayAfterRevDto.Transaction.IsReversed);
        Assert.False(replayAfterRevDto.Transaction.CanReverse);
        Assert.Equal(ExcessPaymentStatus.Unpaid, replayAfterRevDto.CurrentPaymentStatus);
        Assert.True(replayAfterRevDto.CanCollect);

        // 4. Reversal idempotent retry & mismatch tests
        var revRetryRes = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{col1.Transaction.Id}/reverse", admin1Token,
            new ReverseOrderPaymentRequestDto(revOpId, "  Reversal reason  "));
        Assert.Equal(HttpStatusCode.OK, revRetryRes.StatusCode);
        var revRetryDto = (await revRetryRes.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(revRetryDto.IsIdempotentRetry);
        Assert.Equal(ExcessPaymentStatus.Unpaid, revRetryDto.CurrentPaymentStatus);

        var revDiffReason = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{col1.Transaction.Id}/reverse", admin1Token,
            new ReverseOrderPaymentRequestDto(revOpId, "Different reason"));
        Assert.Equal(HttpStatusCode.Conflict, revDiffReason.StatusCode);
        Assert.Equal(ApiErrorCodes.OperationIdConflict, (await ReadProblemAsync(revDiffReason)).ErrorCode);

        // 5. Completed session STILL allows exact idempotent retry (with CanCollect = false, CanReverse = false)
        await TransitionSessionStatusAsync(factory, session1.Id, DailySessionStatus.Completed, admin1.Id, 500m);
        var replayCompleted = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/order-payments/{col1.Transaction.Id}/reverse", admin1Token,
            new ReverseOrderPaymentRequestDto(revOpId, "Reversal reason"));
        Assert.Equal(HttpStatusCode.OK, replayCompleted.StatusCode);
        var completedDto = (await replayCompleted.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(completedDto.IsIdempotentRetry);
        Assert.False(completedDto.CanCollect);
        Assert.False(completedDto.CanReverse);

        // 6. Cross-session OperationId reuse fails with 409 OPERATION_ID_CONFLICT
        var session2 = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2027, 2, 5), DailySessionStatus.Closed, new TimeOnly(8, 0), new TimeOnly(10, 50));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dp2 = new DailyParticipant { DailySessionId = session2.Id, UserId = emp1.Id, EmployeeFullNameSnapshot = emp1.FullName };
        db.DailyParticipants.Add(dp2);
        await db.SaveChangesAsync();
        var ordS2 = new Order
        {
            DailyParticipantId = dp2.Id,
            Status = OrderStatus.Confirmed,
            OrderRevision = 1,
            SubmittedAtUtc = time.GetUtcNow().UtcDateTime,
            Items =
            [
                new OrderItem
                {
                    FoodItemId = excessItem.Id,
                    FoodItemNameSnapshot = excessItem.Name,
                    UnitSnapshot = excessItem.Unit,
                    UnitPriceSnapshot = excessItem.Price,
                    Quantity = 1
                }
            ]
        };
        db.Orders.Add(ordS2);
        await db.SaveChangesAsync();
        dbHelper.TrackOrder(ordS2.Id);
        db.OrderApprovals.Add(new OrderApproval(
            ordS2.Id, 1, admin1.Id, ApprovalDecision.Approved, 5400m, 400m, time.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync();

        var crossSession = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{ordS2.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(colOpId, 1, Convert.ToBase64String(ordS2.RowVersion), "First note"));
        Assert.Equal(HttpStatusCode.Conflict, crossSession.StatusCode);
        Assert.Equal(ApiErrorCodes.OperationIdConflict, (await ReadProblemAsync(crossSession)).ErrorCode);
    }

    [Fact]
    public async Task Payments_ConcurrentCollectionReversalAndSecurityRaces_MaintainSingleActiveLedgerInvariant()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 2, 6, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin1 = await dbHelper.CreateTestUserAsync("conc_adm1", StrongPassword, true, false, RoleNames.Admin);
        var admin2 = await dbHelper.CreateTestUserAsync("conc_adm2", StrongPassword, true, false, RoleNames.Admin);
        var emp1 = await dbHelper.CreateTestUserAsync("conc_emp1", StrongPassword, true, false, RoleNames.Employee);
        var emp2 = await dbHelper.CreateTestUserAsync("conc_emp2", StrongPassword, true, false, RoleNames.Employee);
        var emp3 = await dbHelper.CreateTestUserAsync("conc_emp3", StrongPassword, true, false, RoleNames.Employee);

        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 2, 6), DailySessionStatus.Open, emp1, emp2, emp3);
        var (_, _, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var admin1Token = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        var admin2Token = await LoginTokenAsync(client, admin2.UserName!, StrongPassword);
        var emp1Token = await LoginTokenAsync(client, emp1.UserName!, StrongPassword);
        var emp2Token = await LoginTokenAsync(client, emp2.UserName!, StrongPassword);
        var emp3Token = await LoginTokenAsync(client, emp3.UserName!, StrongPassword);

        var ord1 = await ApproveOrderAsync(client, admin1Token, await CreateSubmittedOrderAsync(client, dbHelper, emp1Token, excessItem));
        var ord2 = await ApproveOrderAsync(client, admin1Token, await CreateSubmittedOrderAsync(client, dbHelper, emp2Token, excessItem));
        var ord3 = await ApproveOrderAsync(client, admin1Token, await CreateSubmittedOrderAsync(client, dbHelper, emp3Token, excessItem));

        time.SetUtcNow(new DateTimeOffset(2027, 2, 6, 8, 15, 0, TimeSpan.Zero));
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Closed);

        // Race 1: Two concurrent collections with DIFFERENT OperationIds -> 1 x 200, 1 x 409, exactly 1 payment row
        var colRaceTasks = new[]
        {
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{ord1.Id}/collection", admin1Token,
                new CollectOrderExcessRequestDto(Guid.NewGuid(), ord1.OrderRevision, ord1.RowVersion, "A1")),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{ord1.Id}/collection", admin2Token,
                new CollectOrderExcessRequestDto(Guid.NewGuid(), ord1.OrderRevision, ord1.RowVersion, "A2"))
        };
        var colRaceRes = await Task.WhenAll(colRaceTasks);
        Assert.Equal(1, colRaceRes.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, colRaceRes.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        // Race 2: Two concurrent collections with SAME OperationId -> no 500, exactly 1 payment row committed
        var sharedOpId = Guid.NewGuid();
        var sameOpRes = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{ord2.Id}/collection", admin1Token,
                new CollectOrderExcessRequestDto(sharedOpId, ord2.OrderRevision, ord2.RowVersion, "SharedOp")),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{ord2.Id}/collection", admin1Token,
                new CollectOrderExcessRequestDto(sharedOpId, ord2.OrderRevision, ord2.RowVersion, "SharedOp")));
        Assert.All(sameOpRes, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        // Race 3: Concurrent reversals of ord1's active payment -> 1 x 200, 1 x 409 PAYMENT_ALREADY_REVERSED
        var ord1CollectionDto = (await colRaceRes.Single(r => r.StatusCode == HttpStatusCode.OK)
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

        var revRaceRes = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{ord1CollectionDto.Transaction.Id}/reverse", admin1Token,
                new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "R1")),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{ord1CollectionDto.Transaction.Id}/reverse", admin2Token,
                new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "R2")));
        Assert.Equal(1, revRaceRes.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, revRaceRes.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        // Race 4: Concurrent collection vs Admin logout on ord3 -> either collection succeeds before logout or fails cleanly with 401
        var colLogoutRes = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{ord3.Id}/collection", admin1Token,
                new CollectOrderExcessRequestDto(Guid.NewGuid(), ord3.OrderRevision, ord3.RowVersion, "RaceLogout")),
            SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/auth/logout", admin1Token));
        Assert.Contains(colLogoutRes[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
        Assert.Equal(HttpStatusCode.NoContent, colLogoutRes[1].StatusCode);

        // Post-logout call ALWAYS fails 401
        var afterLogout = await SendWithBearerAsync(
            client, HttpMethod.Post, $"/api/v1/orders/{ord3.Id}/collection", admin1Token,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), ord3.OrderRevision, ord3.RowVersion, "AfterLogout"));
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);

        // Race 5: Concurrent deactivation vs collection on ord3 (if not yet collected) using a fresh admin2 and superAdmin token
        var superAdmin = await dbHelper.CreateTestUserAsync("conc_sup", StrongPassword, true, false, RoleNames.Admin);
        var superToken = await LoginTokenAsync(client, superAdmin.UserName!, StrongPassword);
        var deactAdmin = await dbHelper.CreateTestUserAsync("conc_deadm", StrongPassword, true, false, RoleNames.Admin);
        var deactAdminToken = await LoginTokenAsync(client, deactAdmin.UserName!, StrongPassword);
        var currentOrd3 = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{ord3.Id}", superToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        var colDeactRes = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{ord3.Id}/collection", deactAdminToken,
                new CollectOrderExcessRequestDto(Guid.NewGuid(), currentOrd3.OrderRevision, currentOrd3.RowVersion, "RaceDeact")),
            SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/employees/{deactAdmin.Id}/status", superToken,
                new MasnadFood.Core.Contracts.Employees.SetEmployeeStatusRequestDto(false)));
        Assert.Contains(colDeactRes[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.Conflict });
        Assert.Equal(HttpStatusCode.OK, colDeactRes[1].StatusCode);

        // Verify SQL payment row counts for ord1 (2 rows: C1, R1) and ord2 (1 row: C1)
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(2, await db.OrderPayments.CountAsync(p => p.OrderId == ord1.Id));
        Assert.Equal(1, await db.OrderPayments.CountAsync(p => p.OrderId == ord2.Id));
    }

    [Fact]
    public async Task PaymentQueries_SessionCollections_LedgerHistory_PrivacyAndCorruptionFailClosed()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 2, 7, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("qry_adm", StrongPassword, true, false, RoleNames.Admin);
        var collectorAdmin = await dbHelper.CreateTestUserAsync("qry_col_adm", StrongPassword, true, false, RoleNames.Admin);
        var empPaid = await dbHelper.CreateTestUserAsync("qry_emp1", StrongPassword, true, false, RoleNames.Employee);
        var empUnpaid = await dbHelper.CreateTestUserAsync("qry_emp2", StrongPassword, true, false, RoleNames.Employee);
        var empWithin = await dbHelper.CreateTestUserAsync("qry_emp3", StrongPassword, true, false, RoleNames.Employee);
        var empDraft = await dbHelper.CreateTestUserAsync("qry_emp4", StrongPassword, true, false, RoleNames.Employee);

        var session = await CreateSessionWithParticipantsAsync(
            factory, dbHelper, new DateOnly(2027, 2, 7), DailySessionStatus.Open, empPaid, empUnpaid, empWithin, empDraft);
        var (_, withinItem, excessItem, secondExcess) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var collectorToken = await LoginTokenAsync(client, collectorAdmin.UserName!, StrongPassword);
        var empPaidToken = await LoginTokenAsync(client, empPaid.UserName!, StrongPassword);
        var empUnpaidToken = await LoginTokenAsync(client, empUnpaid.UserName!, StrongPassword);
        var empWithinToken = await LoginTokenAsync(client, empWithin.UserName!, StrongPassword);
        var empDraftToken = await LoginTokenAsync(client, empDraft.UserName!, StrongPassword);

        var paidOrder = await ApproveOrderAsync(client, adminToken, await CreateSubmittedOrderAsync(client, dbHelper, empPaidToken, excessItem)); // excess 400
        var unpaidOrder = await ApproveOrderAsync(client, adminToken, await CreateSubmittedOrderAsync(client, dbHelper, empUnpaidToken, secondExcess)); // excess 300
        _ = await CreateSubmittedOrderAsync(client, dbHelper, empWithinToken, withinItem); // zero excess
        var draftOrderRes = await SendWithBearerAsync(
            client, HttpMethod.Put, "/api/v1/orders/my-today", empDraftToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(excessItem.Id, 1, excessItem.Price)], null));
        Assert.Equal(HttpStatusCode.OK, draftOrderRes.StatusCode);
        var draftOrder = (await draftOrderRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draftOrder.Id);

        // Advance time past closing window while still Open -> GET collections shows OrderingWindowEnded=true, CanCollect=false
        time.SetUtcNow(new DateTimeOffset(2027, 2, 7, 8, 10, 0, TimeSpan.Zero));
        var openCols = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/collections", adminToken))
            .Content.ReadFromJsonAsync<DailySessionCollectionsDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(openCols.OrderingWindowEnded);
        Assert.Equal(2, openCols.Orders.TotalCount);
        Assert.All(openCols.Orders.Items, i => Assert.False(i.CanCollect));

        // Transition to Closed, collect C1 -> reverse R1 -> recollect C2 on paidOrder
        await TransitionSessionStatusAsync(factory, session.Id, DailySessionStatus.Closed);
        var c1 = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{paidOrder.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), paidOrder.OrderRevision, paidOrder.RowVersion, "First attempt")))
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

        time.Advance(TimeSpan.FromMinutes(2));
        _ = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{c1.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "Fix"));

        time.Advance(TimeSpan.FromMinutes(2));
        var paidRefreshed = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{paidOrder.Id}", adminToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        var c2 = (await (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{paidOrder.Id}/collection", collectorToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), paidRefreshed.OrderRevision, paidRefreshed.RowVersion, "Staff Secret Desk Note")))
            .Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

        // 1. Non-existent session -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions/999999/collections", adminToken)).StatusCode);

        // 2. GET /daily-sessions/{id}/collections filtered to Unpaid preserves session-wide totals!
        var unpaidFiltered = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/collections?paymentStatus=Unpaid", adminToken))
            .Content.ReadFromJsonAsync<DailySessionCollectionsDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(15700m, unpaidFiltered.TotalMealCost); // 5400 + 5300 + 5000 (Draft excluded)
        Assert.Equal(15000m, unpaidFiltered.TotalCompanyFoodShare);
        Assert.Equal(700m, unpaidFiltered.TotalEmployeeExcess);
        Assert.Equal(400m, unpaidFiltered.TotalCollectedExcess);
        Assert.Equal(300m, unpaidFiltered.TotalOutstandingExcess);
        Assert.Equal(1, unpaidFiltered.EmployeesWithOutstandingExcessCount);
        var singleUnpaid = Assert.Single(unpaidFiltered.Orders.Items);
        Assert.Equal(unpaidOrder.Id, singleUnpaid.OrderId);
        Assert.True(singleUnpaid.CanCollect);
        Assert.Null(singleUnpaid.ActiveCollectionPaymentId);

        // Filtered to Paid shows ActiveCollectionPaymentId = c2.Transaction.Id
        var paidFiltered = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/collections?paymentStatus=Paid", adminToken))
            .Content.ReadFromJsonAsync<DailySessionCollectionsDto>(ContractJsonSerializerOptions.Default))!;
        var singlePaid = Assert.Single(paidFiltered.Orders.Items);
        Assert.Equal(paidOrder.Id, singlePaid.OrderId);
        Assert.Equal(c2.Transaction.Id, singlePaid.ActiveCollectionPaymentId);
        Assert.True(singlePaid.CanReverse);
        Assert.False(singlePaid.CanCollect);

        // 3. GET /daily-sessions/{id} reflects updated financial totals and keeps DeliveryFee = null
        var sessDetail = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}", adminToken))
            .Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(400m, sessDetail.TotalCollectedExcess);
        Assert.Equal(300m, sessDetail.TotalOutstandingExcess);
        Assert.Null(sessDetail.DeliveryFee);

        // 4. GET /order-payments history + filters
        var badRange = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/order-payments?fromUtc=2027-02-10T00:00:00Z&toUtc=2027-02-01T00:00:00Z", adminToken);
        Assert.Equal(HttpStatusCode.BadRequest, badRange.StatusCode);

        var history = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/order-payments?dailySessionId={session.Id}", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<OrderPaymentLedgerItemDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(3, history.TotalCount);
        // Descending order: C2, R1, C1
        Assert.Equal(c2.Transaction.Id, history.Items[0].Id);
        Assert.False(history.Items[0].IsReversed);
        Assert.Equal(PaymentTransactionType.Reversal, history.Items[1].TransactionType);
        Assert.Equal(c1.Transaction.Id, history.Items[2].Id);
        Assert.True(history.Items[2].IsReversed);

        // Filter by TransactionType=Reversal
        var revOnly = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/order-payments?orderId={paidOrder.Id}&transactionType=Reversal", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<OrderPaymentLedgerItemDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Single(revOnly.Items);
        Assert.Equal("Fix", revOnly.Items[0].Note);

        // 5. Employee privacy: my-today & GET /orders/{id} never leak OperationId, payment ID, collector name, or staff note
        var empRaw = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", empPaidToken)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Staff Secret Desk Note", empRaw, StringComparison.Ordinal);
        Assert.DoesNotContain(c2.Transaction.OperationId.ToString(), empRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(collectorAdmin.FullName, empRaw, StringComparison.Ordinal);
        Assert.DoesNotContain("performedBy", empRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("activeCollectionPaymentId", empRaw, StringComparison.OrdinalIgnoreCase);

        var empOrderDto = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{paidOrder.Id}", empPaidToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(ExcessPaymentStatus.Paid, empOrderDto.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(400m, empOrderDto.FinancialSummary.CollectedExcessAmount);
        Assert.Equal(0m, empOrderDto.FinancialSummary.OutstandingExcessAmount);
        Assert.False(empOrderDto.FinancialSummary.CanCollect);
        Assert.True(empOrderDto.FinancialSummary.CanReverse);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{c2.Transaction.Id}/reverse", empPaidToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "emp forbidden"))).StatusCode);

        // 6. Ledger corruption inserted in SQL -> GET /collections & GET /order-payments fail closed with 409 FINANCIAL_LEDGER_INCONSISTENT
        await using var corruptScope = factory.Services.CreateAsyncScope();
        var corruptDb = corruptScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var beforeCount = await corruptDb.OrderPayments.CountAsync(p => p.OrderId == paidOrder.Id);

        // Insert a second unreversed Collection on paidOrder directly via EF (allowed by SQL schema, forbidden by ledger invariant)
        corruptDb.OrderPayments.Add(OrderPayment.CreateCollection(
            Guid.NewGuid(),
            paidOrder.Id,
            paidOrder.OrderRevision,
            400m,
            admin.Id,
            time.GetUtcNow().UtcDateTime.AddMinutes(5),
            "Injected duplicate active collection"));
        await corruptDb.SaveChangesAsync();

        var corruptColRead = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/collections", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, corruptColRead.StatusCode);
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, (await ReadProblemAsync(corruptColRead)).ErrorCode);

        var corruptLedgerRead = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/order-payments?orderId={paidOrder.Id}", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, corruptLedgerRead.StatusCode);
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, (await ReadProblemAsync(corruptLedgerRead)).ErrorCode);

        // Read calls never mutated DB row counts
        Assert.Equal(beforeCount + 1, await corruptDb.OrderPayments.AsNoTracking().CountAsync(p => p.OrderId == paidOrder.Id));
    }
}

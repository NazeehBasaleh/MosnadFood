using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;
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
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class SessionExportAndCompletionIntegrationTests
{
    private const string StrongPassword = "StrongPass!2026";

    private sealed class FaultOnSessionAuditInterceptor(string blockedAction) : SaveChangesInterceptor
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

    private sealed class DelegatePdfRenderer(Func<RestaurantOrderPdfModel, CancellationToken, byte[]> handler) : IRestaurantOrderPdfRenderer
    {
        public byte[] Render(RestaurantOrderPdfModel model, CancellationToken cancellationToken = default) =>
            handler(model, cancellationToken);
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

    private static async Task<(FoodCategory Cat, FoodItem WithinItem, FoodItem ExcessItem, FoodItem SecondWithinItem)> SeedMenuAsync(
        MasnadFoodApiFactory factory,
        SqlServerAuthTestHelper dbHelper)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var cat = new FoodCategory { Name = $"ExpCat_{suffix}", IsActive = true };
        db.FoodCategories.Add(cat);
        await db.SaveChangesAsync();
        dbHelper.TrackCategory(cat.Id);

        var withinItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"مندي دجاج {suffix}", Unit = "نفر", Price = 2500m, IsAvailable = true };
        var excessItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"زربيان لحم ملكي {suffix}", Unit = "صحن", Price = 5400m, IsAvailable = true };
        var secondWithin = new FoodItem { FoodCategoryId = cat.Id, Name = $"سلطة عربية {suffix}", Unit = "طبق", Price = 1500m, IsAvailable = true };

        db.FoodItems.AddRange(withinItem, excessItem, secondWithin);
        await db.SaveChangesAsync();
        dbHelper.TrackItem(withinItem.Id);
        dbHelper.TrackItem(excessItem.Id);
        dbHelper.TrackItem(secondWithin.Id);

        return (cat, withinItem, excessItem, secondWithin);
    }

    private static async Task<DailySession> CreateSessionWithParticipantsAsync(
        MasnadFoodApiFactory factory,
        SqlServerAuthTestHelper dbHelper,
        DateOnly businessDate,
        DailySessionStatus status,
        string restaurantName = "مطعم الشيباني",
        params ApplicationUser[] participants)
    {
        var session = await dbHelper.CreateTestDailySessionAsync(
            businessDate,
            status,
            new TimeOnly(8, 0),
            new TimeOnly(10, 50),
            s =>
            {
                s.RestaurantName = restaurantName;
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
        params (FoodItem Item, int Quantity)[] lines)
    {
        var input = lines.Select(x => new OrderLineInputDto(x.Item.Id, x.Quantity, x.Item.Price)).ToArray();
        var putRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            employeeToken,
            new UpsertMyTodayOrderRequestDto(input, null));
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

    private static async Task<DailySessionDetailDto> GetSessionDetailAsync(
        HttpClient client,
        string adminToken,
        int sessionId)
    {
        var res = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{sessionId}", adminToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;
    }

    private static async Task CloseSessionAsync(MasnadFoodApiFactory factory, int sessionId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var s = await db.DailySessions.SingleAsync(x => x.Id == sessionId);
        s.Status = DailySessionStatus.Closed;
        s.ClosedAtUtc = DateTime.UtcNow;
        s.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ExportAndCompletion_AuthorizationAndSecurityInvariants_EnforcedAcrossAllFourEndpoints()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 3, 1, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("ec_adm1", StrongPassword, true, false, RoleNames.Admin);
        var tempAdmin = await dbHelper.CreateTestUserAsync("ec_tmp1", StrongPassword, true, true, RoleNames.Admin);
        var disabledAdmin = await dbHelper.CreateTestUserAsync("ec_dis1", StrongPassword, false, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("ec_emp1", StrongPassword, true, false, RoleNames.Employee);
        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 3, 1), DailySessionStatus.Closed, "مطعم الحمراء", emp);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var tempToken = await LoginTokenAsync(client, tempAdmin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);
        var rv = Convert.ToBase64String(session.RowVersion);

        var exportReq = new ConcurrencyCommandDto(rv);
        var completeReq = new CompleteDailySessionRequestDto(DailySessionCompletionMode.ZeroOrder, null, null, 0m, rv);

        // Anonymous -> 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/v1/daily-sessions/{session.Id}/export/preview")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"/api/v1/daily-sessions/{session.Id}/export", exportReq, ContractJsonSerializerOptions.Default)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/v1/daily-sessions/{session.Id}/export/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"/api/v1/daily-sessions/{session.Id}/complete", completeReq, ContractJsonSerializerOptions.Default)).StatusCode);

        // Active Employee -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/preview", empToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", empToken, exportReq)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/pdf", empToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", empToken, completeReq)).StatusCode);

        // MustChangePassword Admin -> 403 AUTH_PASSWORD_CHANGE_REQUIRED
        var tmpPreview = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/preview", tempToken);
        Assert.Equal(HttpStatusCode.Forbidden, tmpPreview.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthPasswordChangeRequired, (await ReadProblemAsync(tmpPreview)).ErrorCode);

        // Logout revokes token immediately -> 401 AUTH_TOKEN_REVOKED
        var revokeAdmin = await dbHelper.CreateTestUserAsync("ec_rev1", StrongPassword, true, false, RoleNames.Admin);
        var revToken = await LoginTokenAsync(client, revokeAdmin.UserName!, StrongPassword);
        Assert.Equal(HttpStatusCode.NoContent, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/auth/logout", revToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/preview", revToken)).StatusCode);

        // Disabled Admin cannot login
        var disLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(disabledAdmin.UserName!, StrongPassword), ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.Forbidden, disLogin.StatusCode);

        // Clean Admin preview works
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/preview", adminToken)).StatusCode);
    }

    [Fact]
    public async Task ExportPreviewAndExport_TwoPhaseValidation_PdfStructure_HistoricalIsolation_AndRollbacks()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 3, 2, 6, 0, 0, TimeSpan.Zero)); // 09:00 Aden
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("ex_adm", StrongPassword, true, false, RoleNames.Admin);
        var emp1 = await dbHelper.CreateTestUserAsync("ex_emp1", StrongPassword, true, false, RoleNames.Employee);
        var emp2 = await dbHelper.CreateTestUserAsync("ex_emp2", StrongPassword, true, false, RoleNames.Employee);
        var emp3 = await dbHelper.CreateTestUserAsync("ex_emp3", StrongPassword, true, false, RoleNames.Employee);
        var empDraft = await dbHelper.CreateTestUserAsync("ex_draft", StrongPassword, true, false, RoleNames.Employee);

        var session = await CreateSessionWithParticipantsAsync(
            factory, dbHelper, new DateOnly(2027, 3, 2), DailySessionStatus.Open, "مطعم التواهي التاريخي", emp1, emp2, emp3, empDraft);
        var (_, withinItem, excessItem, secondWithin) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var emp1Token = await LoginTokenAsync(client, emp1.UserName!, StrongPassword);
        var emp2Token = await LoginTokenAsync(client, emp2.UserName!, StrongPassword);
        var emp3Token = await LoginTokenAsync(client, emp3.UserName!, StrongPassword);
        var empDraftToken = await LoginTokenAsync(client, empDraft.UserName!, StrongPassword);

        // Emp1 orders 2x withinItem (2500 each = 5000); Emp2 orders 1x excessItem (5400, pending); Emp3 orders 1x withinItem + 1x secondWithin (4000)
        _ = await CreateSubmittedOrderAsync(client, dbHelper, emp1Token, (withinItem, 2));
        var pendingOrd = await CreateSubmittedOrderAsync(client, dbHelper, emp2Token, (excessItem, 1));
        _ = await CreateSubmittedOrderAsync(client, dbHelper, emp3Token, (withinItem, 1), (secondWithin, 1));

        // Draft order excluded from preview & export
        var draftPut = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empDraftToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(secondWithin.Id, 3, secondWithin.Price)], null));
        Assert.Equal(HttpStatusCode.OK, draftPut.StatusCode);
        var draftDto = (await draftPut.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draftDto.Id);

        // Missing session preview -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions/999999/export/preview", adminToken)).StatusCode);

        // 1. Preview during Open session shows aggregated confirmed items & CanExport = false (and no DB writes)
        var previewOpen = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/preview", adminToken))
            .Content.ReadFromJsonAsync<DailySessionExportPreviewDto>(ContractJsonSerializerOptions.Default))!;
        Assert.False(previewOpen.CanExport);
        Assert.Equal(2, previewOpen.ConfirmedOrdersCount);
        Assert.Equal(1, previewOpen.PendingApprovalsCount);
        Assert.Equal(9000m, previewOpen.TotalMealCost); // (2+1)*2500 + 1500
        Assert.Equal(3, previewOpen.AggregatedItems.Single(i => i.FoodItemId == withinItem.Id).TotalQuantity);

        // Exporting Open session -> 409 INVALID_SESSION_STATE_TRANSITION
        var curDetail = await GetSessionDetailAsync(client, adminToken, session.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(curDetail.RowVersion))).StatusCode);

        // Advance time past closing cutoff (11:10 Aden) while still Open -> still rejected!
        time.SetUtcNow(new DateTimeOffset(2027, 3, 2, 8, 10, 0, TimeSpan.Zero));
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(curDetail.RowVersion))).StatusCode);

        // Close session (now pending approval still remains!) -> preview shows pending approval blocker, export returns 409 SESSION_EXPORT_BLOCKED_PENDING_APPROVALS
        await CloseSessionAsync(factory, session.Id);
        curDetail = await GetSessionDetailAsync(client, adminToken, session.Id);

        var previewBlocked = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/preview", adminToken))
            .Content.ReadFromJsonAsync<DailySessionExportPreviewDto>(ContractJsonSerializerOptions.Default))!;
        Assert.False(previewBlocked.CanExport);
        Assert.Contains("pending", previewBlocked.ExportBlockedReason!, StringComparison.OrdinalIgnoreCase);

        var exportBlocked = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(curDetail.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, exportBlocked.StatusCode);
        Assert.Equal(ApiErrorCodes.SessionExportBlockedPendingApprovals, (await ReadProblemAsync(exportBlocked)).ErrorCode);

        // Historical PDF download while still Closed -> 409 HISTORICAL_EXPORT_UNAVAILABLE
        var pdfBeforeExport = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/pdf", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, pdfBeforeExport.StatusCode);
        Assert.Equal(ApiErrorCodes.HistoricalExportUnavailable, (await ReadProblemAsync(pdfBeforeExport)).ErrorCode);

        // Approve pending order (employee excess remains UNPAID; unpaid excess must NOT block export!)
        _ = await ApproveOrderAsync(client, adminToken, pendingOrd, "Excess approved; unpaid is fine for export");

        // Preview now shows CanExport = true, 3 confirmed orders, TotalMealCost = 14400
        var previewReady = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/preview", adminToken))
            .Content.ReadFromJsonAsync<DailySessionExportPreviewDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(previewReady.CanExport);
        Assert.Null(previewReady.ExportBlockedReason);
        Assert.Equal(3, previewReady.ConfirmedOrdersCount);
        Assert.Equal(0, previewReady.PendingApprovalsCount);
        Assert.Equal(14400m, previewReady.TotalMealCost);

        // 2. Renderer fault leaves session Closed with zero audit rows
        await using (var failRenderFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: s =>
            {
                s.RemoveAll<IRestaurantOrderPdfRenderer>();
                s.AddSingleton<IRestaurantOrderPdfRenderer>(new DelegatePdfRenderer((_, _) => throw new InvalidOperationException("Simulated renderer crash")));
            }))
        {
            using var failClient = failRenderFactory.CreateClient();
            var failRes = await SendWithBearerAsync(failClient, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(curDetail.RowVersion));
            Assert.Equal(HttpStatusCode.InternalServerError, failRes.StatusCode);

            var afterFailDetail = await GetSessionDetailAsync(client, adminToken, session.Id);
            Assert.Equal(DailySessionStatus.Closed, afterFailDetail.Status);
            Assert.Null(afterFailDetail.ExportedAtUtc);
        }

        // 3. Audit fault in Phase C rolls back Exported transition cleanly
        var auditFault = new FaultOnSessionAuditInterceptor("DailySessionExported");
        await using (var auditFaultFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: s =>
            {
                s.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                s.AddDbContext<ApplicationDbContext>((sp, opts) =>
                {
                    opts.UseSqlServer(MasnadFoodApiFactory.TestConnectionString);
                    opts.AddInterceptors(
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.UtcTimestampSaveChangesInterceptor>(),
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.AppendOnlySaveChangesInterceptor>(),
                        auditFault);
                });
            }))
        {
            using var auditFaultClient = auditFaultFactory.CreateClient();
            var auditRes = await SendWithBearerAsync(auditFaultClient, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(curDetail.RowVersion));
            Assert.Equal(HttpStatusCode.InternalServerError, auditRes.StatusCode);

            var afterAuditFail = await GetSessionDetailAsync(client, adminToken, session.Id);
            Assert.Equal(DailySessionStatus.Closed, afterAuditFail.Status);
            Assert.Null(afterAuditFail.ExportedAtUtc);
        }

        // 4. Genuine Export succeeds cleanly -> application/pdf + Exported + AuditLog!
        var exportRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(curDetail.RowVersion));
        Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
        Assert.Equal("application/pdf", exportRes.Content.Headers.ContentType?.MediaType);
        Assert.Contains("mosnad-food-restaurant-order-2027-03-02.pdf", exportRes.Content.Headers.ContentDisposition?.ToString() ?? string.Empty);
        Assert.True(exportRes.Headers.CacheControl?.NoStore ?? false);

        var exportedBytes = await exportRes.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(exportedBytes, 0, 5));

        var exportedDetail = await GetSessionDetailAsync(client, adminToken, session.Id);
        Assert.Equal(DailySessionStatus.Exported, exportedDetail.Status);
        Assert.Equal(admin.Id, exportedDetail.ExportedByUserId);
        Assert.NotNull(exportedDetail.ExportedAtUtc);

        // Repeated export rejected without changing ExportedAtUtc/ExportedByUserId
        var reExport = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(exportedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, reExport.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidSessionStateTransition, (await ReadProblemAsync(reExport)).ErrorCode);

        // 5. Historical isolation check: mutate live menu price, menu name, AND SystemSettings.RestaurantName -> GET /export/pdf retains historical snapshot!
        await using (var mutScope = factory.Services.CreateAsyncScope())
        {
            var mutDb = mutScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var liveWithin = await mutDb.FoodItems.SingleAsync(f => f.Id == withinItem.Id);
            liveWithin.Price = 9999m;
            liveWithin.Name = "صنف جديد مغير";
            var settings = await mutDb.SystemSettings.SingleAsync(s => s.Id == SystemDefaults.SystemSettingId);
            settings.RestaurantName = "مطعم مغير مستقبلي";
            settings.RestaurantPhone = "777000000";
            await mutDb.SaveChangesAsync();
        }

        var histRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/pdf", adminToken);
        Assert.Equal(HttpStatusCode.OK, histRes.StatusCode);
        Assert.Equal("application/pdf", histRes.Content.Headers.ContentType?.MediaType);
        var histBytes = await histRes.Content.ReadAsByteArrayAsync();

        using (var doc = PdfDocument.Open(histBytes))
        {
            var pages = doc.GetPages().ToArray();
            Assert.True(pages.Length >= 1);
            var fonts = pages.SelectMany(p => p.Letters).Select(l => l.FontName).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct().ToArray();
            Assert.Contains(fonts, f => f!.Contains("Readex", StringComparison.OrdinalIgnoreCase));
            var text = string.Join("\n", pages.Select(p => p.Text)).Replace("\0", string.Empty);
            Assert.Contains("2027-03-02", text);
            Assert.Contains("14,400", text);
            Assert.Contains("2,500", text);
            Assert.DoesNotContain("9,999", text);
            Assert.DoesNotContain("777000000", text);
            Assert.DoesNotContain(emp1.FullName, text);
            Assert.DoesNotContain(emp2.FullName, text);
        }

        // Verify exact audit count: only 1 DailySessionExported event created (downloads do not create exports)
        await using var auditVerifyScope = factory.Services.CreateAsyncScope();
        var auditDb = auditVerifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await auditDb.AuditLogs.CountAsync(a =>
            a.EntityType == nameof(DailySession)
            && a.EntityId == session.Id.ToString()
            && a.Action == "DailySessionExported"));
    }

    [Fact]
    public async Task ExportTwoPhase_ConcurrentCollectionSucceeds_SnapshotMutationAndAdminRevocationAbortCleanly()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 3, 3, 6, 0, 0, TimeSpan.Zero));
        await using var baseFactory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(baseFactory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin1 = await dbHelper.CreateTestUserAsync("tp_adm1", StrongPassword, true, false, RoleNames.Admin);
        var admin2 = await dbHelper.CreateTestUserAsync("tp_adm2", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("tp_emp", StrongPassword, true, false, RoleNames.Employee);
        var session = await CreateSessionWithParticipantsAsync(baseFactory, dbHelper, new DateOnly(2027, 3, 3), DailySessionStatus.Open, "مطعم العدني", emp);
        var (_, _, excessItem, _) = await SeedMenuAsync(baseFactory, dbHelper);

        using var baseClient = baseFactory.CreateClient();
        var a1Token = await LoginTokenAsync(baseClient, admin1.UserName!, StrongPassword);
        var a2Token = await LoginTokenAsync(baseClient, admin2.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(baseClient, emp.UserName!, StrongPassword);

        var order = await ApproveOrderAsync(baseClient, a1Token, await CreateSubmittedOrderAsync(baseClient, dbHelper, empToken, (excessItem, 1)));
        time.SetUtcNow(new DateTimeOffset(2027, 3, 3, 8, 15, 0, TimeSpan.Zero));
        await CloseSessionAsync(baseFactory, session.Id);

        // Scenario A: Admin logout during Phase B render -> Phase C rejects 401 AUTH_TOKEN_REVOKED, keeps session Closed
        var curDetail = await GetSessionDetailAsync(baseClient, a1Token, session.Id);
        await using (var revokeFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: s =>
            {
                s.RemoveAll<IRestaurantOrderPdfRenderer>();
                s.AddSingleton<IRestaurantOrderPdfRenderer>(new DelegatePdfRenderer((model, ct) =>
                {
                    var real = new RestaurantOrderPdfRenderer(Options.Create(new RestaurantOrderPdfOptions()));
                    var bytes = real.Render(model, ct);
                    // Revoke admin2's token out-of-band while locks are released in Phase B!
                    using var innerClient = baseFactory.CreateClient();
                    var logoutRes = SendWithBearerAsync(innerClient, HttpMethod.Post, "/api/v1/auth/logout", a2Token).GetAwaiter().GetResult();
                    Assert.Equal(HttpStatusCode.NoContent, logoutRes.StatusCode);
                    return bytes;
                }));
            }))
        {
            using var revokeClient = revokeFactory.CreateClient();
            var expFail = await SendWithBearerAsync(revokeClient, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", a2Token, new ConcurrencyCommandDto(curDetail.RowVersion));
            Assert.Equal(HttpStatusCode.Unauthorized, expFail.StatusCode);
            Assert.Equal(DailySessionStatus.Closed, (await GetSessionDetailAsync(baseClient, a1Token, session.Id)).Status);
        }

        // Scenario B: Employee excess cash collection during Phase B render DOES NOT invalidate Phase C!
        await using var collectDuringExportFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: s =>
            {
                s.RemoveAll<IRestaurantOrderPdfRenderer>();
                s.AddSingleton<IRestaurantOrderPdfRenderer>(new DelegatePdfRenderer((model, ct) =>
                {
                    var real = new RestaurantOrderPdfRenderer(Options.Create(new RestaurantOrderPdfOptions()));
                    var bytes = real.Render(model, ct);
                    // Perform cash collection while Phase B PDF rendering runs outside TX
                    using var innerClient = baseFactory.CreateClient();
                    var colRes = SendWithBearerAsync(innerClient, HttpMethod.Post, $"/api/v1/orders/{order.Id}/collection", a1Token,
                        new CollectOrderExcessRequestDto(Guid.NewGuid(), order.OrderRevision, order.RowVersion, "Paid during PDF render")).GetAwaiter().GetResult();
                    Assert.Equal(HttpStatusCode.OK, colRes.StatusCode);
                    return bytes;
                }));
            });

        using var okClient = collectDuringExportFactory.CreateClient();
        var expSuccess = await SendWithBearerAsync(okClient, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", a1Token, new ConcurrencyCommandDto(curDetail.RowVersion));
        Assert.Equal(HttpStatusCode.OK, expSuccess.StatusCode);
        var finalState = await GetSessionDetailAsync(baseClient, a1Token, session.Id);
        Assert.Equal(DailySessionStatus.Exported, finalState.Status);
        Assert.Equal(400m, finalState.TotalCollectedExcess);

        // Scenario C: Snapshot data change during Phase B render -> Phase C detects SESSION_EXPORT_DATA_CHANGED (409)
        time.SetUtcNow(new DateTimeOffset(2027, 3, 4, 8, 15, 0, TimeSpan.Zero));
        a1Token = await LoginTokenAsync(baseClient, admin1.UserName!, StrongPassword);
        var sessionMut = await CreateSessionWithParticipantsAsync(baseFactory, dbHelper, new DateOnly(2027, 3, 4), DailySessionStatus.Closed, "مطعم صنعاء", emp);
        await using (var seedScope = baseFactory.Services.CreateAsyncScope())
        {
            var seedDb = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var part = await seedDb.DailyParticipants.SingleAsync(p => p.DailySessionId == sessionMut.Id);
            var ordMut = new Order
            {
                DailyParticipantId = part.Id,
                Status = OrderStatus.Confirmed,
                OrderRevision = 1,
                SubmittedAtUtc = time.GetUtcNow().UtcDateTime,
                Items = [new OrderItem { FoodItemId = excessItem.Id, FoodItemNameSnapshot = excessItem.Name, UnitSnapshot = excessItem.Unit, UnitPriceSnapshot = 2500m, Quantity = 1 }]
            };
            seedDb.Orders.Add(ordMut);
            await seedDb.SaveChangesAsync();
            dbHelper.TrackOrder(ordMut.Id);
        }

        var mutDetail = await GetSessionDetailAsync(baseClient, a1Token, sessionMut.Id);
        await using (var changeFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: s =>
            {
                s.RemoveAll<IRestaurantOrderPdfRenderer>();
                s.AddSingleton<IRestaurantOrderPdfRenderer>(new DelegatePdfRenderer((model, ct) =>
                {
                    var real = new RestaurantOrderPdfRenderer(Options.Create(new RestaurantOrderPdfOptions()));
                    var bytes = real.Render(model, ct);
                    // Simulate out-of-band confirmed item quantity mutation between Phase A & Phase C
                    using var innerScope = baseFactory.Services.CreateAsyncScope();
                    var innerDb = innerScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var itemRow = innerDb.OrderItems.First(i => i.Order.DailyParticipant.DailySessionId == sessionMut.Id);
                    itemRow.Quantity = 2;
                    innerDb.SaveChanges();
                    return bytes;
                }));
            }))
        {
            using var changeClient = changeFactory.CreateClient();
            var changedRes = await SendWithBearerAsync(changeClient, HttpMethod.Post, $"/api/v1/daily-sessions/{sessionMut.Id}/export", a1Token, new ConcurrencyCommandDto(mutDetail.RowVersion));
            Assert.Equal(HttpStatusCode.Conflict, changedRes.StatusCode);
            Assert.Equal(ApiErrorCodes.ExportSnapshotChanged, (await ReadProblemAsync(changedRes)).ErrorCode);
            Assert.Equal(DailySessionStatus.Closed, (await GetSessionDetailAsync(baseClient, a1Token, sessionMut.Id)).Status);
        }
    }

    [Fact]
    public async Task NormalAndZeroOrderCompletion_FinancialCalculations_AuditRollbacks_AndCompletedProtection()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 3, 5, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("cmp_adm", StrongPassword, true, false, RoleNames.Admin);
        var empExcess = await dbHelper.CreateTestUserAsync("cmp_e1", StrongPassword, true, false, RoleNames.Employee);
        var empWithin = await dbHelper.CreateTestUserAsync("cmp_e2", StrongPassword, true, false, RoleNames.Employee);

        var session = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 3, 5), DailySessionStatus.Open, "مطعم حضرموت", empExcess, empWithin);
        var (_, withinItem, excessItem, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empExcessToken = await LoginTokenAsync(client, empExcess.UserName!, StrongPassword);
        var empWithinToken = await LoginTokenAsync(client, empWithin.UserName!, StrongPassword);

        var excessOrder = await ApproveOrderAsync(client, adminToken, await CreateSubmittedOrderAsync(client, dbHelper, empExcessToken, (excessItem, 1)));
        _ = await CreateSubmittedOrderAsync(client, dbHelper, empWithinToken, (withinItem, 1));

        time.SetUtcNow(new DateTimeOffset(2027, 3, 5, 8, 20, 0, TimeSpan.Zero));
        await CloseSessionAsync(factory, session.Id);

        // ZeroOrder rejected when Confirmed orders exist -> 409 INVALID_COMPLETION_MODE
        var closedDetail = await GetSessionDetailAsync(client, adminToken, session.Id);
        var badZero = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.ZeroOrder, null, null, 0m, closedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, badZero.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidCompletionMode, (await ReadProblemAsync(badZero)).ErrorCode);

        // Normal completion BEFORE export -> 409 INVALID_SESSION_STATE_TRANSITION
        var beforeExport = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1000m, closedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, beforeExport.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidSessionStateTransition, (await ReadProblemAsync(beforeExport)).ErrorCode);

        // Export session cleanly
        var expRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/export", adminToken, new ConcurrencyCommandDto(closedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.OK, expRes.StatusCode);
        var exportedDetail = await GetSessionDetailAsync(client, adminToken, session.Id);

        // Unpaid excess blocks completion -> 409 SESSION_COMPLETION_BLOCKED_UNPAID_EXCESS with OutstandingExcessErrorDetailDto
        var unpaidBlock = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1500m, exportedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, unpaidBlock.StatusCode);
        var unpaidProb = await ReadProblemAsync(unpaidBlock);
        Assert.Equal(ApiErrorCodes.SessionCompletionBlockedUnpaidExcess, unpaidProb.ErrorCode);
        Assert.Contains("400", unpaidProb.Details?.ToString() ?? string.Empty);

        // Missing confirmations or invalid precision -> 400
        var missingConfirm = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, false, 1500m, exportedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.BadRequest, missingConfirm.StatusCode);

        var badPrecision = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1500.001m, exportedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.BadRequest, badPrecision.StatusCode);

        var negativeFee = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, -10m, exportedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.BadRequest, negativeFee.StatusCode);

        // Collect employee excess
        var colRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{excessOrder.Id}/collection", adminToken,
            new CollectOrderExcessRequestDto(Guid.NewGuid(), excessOrder.OrderRevision, excessOrder.RowVersion, "Paid cash"));
        Assert.Equal(HttpStatusCode.OK, colRes.StatusCode);
        var colDto = (await colRes.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

        // Stale RowVersion rejected -> 409 CONCURRENCY_CONFLICT
        var staleRv = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1500m, staleRv))).StatusCode);

        // Audit fault on DailySessionCompleted rolls back atomically -> remains Exported, DeliveryFee = null
        var cmpAuditFault = new FaultOnSessionAuditInterceptor("DailySessionCompleted");
        await using (var faultFactory = new MasnadFoodApiFactory(
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240,
            extraServices: s =>
            {
                s.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                s.AddDbContext<ApplicationDbContext>((sp, opts) =>
                {
                    opts.UseSqlServer(MasnadFoodApiFactory.TestConnectionString);
                    opts.AddInterceptors(
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.UtcTimestampSaveChangesInterceptor>(),
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.AppendOnlySaveChangesInterceptor>(),
                        cmpAuditFault);
                });
            }))
        {
            using var faultClient = faultFactory.CreateClient();
            var faultRes = await SendWithBearerAsync(faultClient, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
                new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1500m, exportedDetail.RowVersion));
            Assert.Equal(HttpStatusCode.InternalServerError, faultRes.StatusCode);

            var checkAfterFault = await GetSessionDetailAsync(client, adminToken, session.Id);
            Assert.Equal(DailySessionStatus.Exported, checkAfterFault.Status);
            Assert.Null(checkAfterFault.DeliveryFee);
        }

        // Valid Normal completion with DeliveryFee = 1500m
        var cmpOkRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1500m, exportedDetail.RowVersion));
        Assert.Equal(HttpStatusCode.OK, cmpOkRes.StatusCode);
        var completed = (await cmpOkRes.Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;

        Assert.Equal(DailySessionStatus.Completed, completed.Status);
        Assert.Equal(1500m, completed.DeliveryFee);
        Assert.Equal(7900m, completed.TotalMealCost);         // 5400 + 2500
        Assert.Equal(7500m, completed.TotalCompanyFoodShare); // 5000 + 2500
        Assert.Equal(400m, completed.TotalEmployeeExcess);
        Assert.Equal(400m, completed.TotalCollectedExcess);
        Assert.Equal(0m, completed.TotalOutstandingExcess);
        Assert.Equal(9000m, completed.CompanyTotalCost);      // 7500 + 1500
        Assert.Equal(9400m, completed.GrandTotal);            // 7900 + 1500
        Assert.False(completed.CanExport);
        Assert.False(completed.CanCompleteNormal);
        Assert.False(completed.CanCompleteZeroOrder);

        // Post-completion protections:
        // 1. Repeated completion -> 409
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{session.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 2000m, completed.RowVersion))).StatusCode);
        // 2. Payment reversal -> 409 REVERSAL_BLOCKED_AFTER_COMPLETION
        var revAfterCmp = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{colDto.Transaction.Id}/reverse", adminToken,
            new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "post completion reversal attempt"));
        Assert.Equal(HttpStatusCode.Conflict, revAfterCmp.StatusCode);
        Assert.Equal(ApiErrorCodes.ReversalBlockedAfterCompletion, (await ReadProblemAsync(revAfterCmp)).ErrorCode);
        // 3. Historical PDF download STILL works cleanly for normal Completed session!
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{session.Id}/export/pdf", adminToken)).StatusCode);

        // -------------------- AD-07 ZERO-ORDER COMPLETION TEST --------------------
        var zeroDate = new DateOnly(2027, 3, 6);
        time.SetUtcNow(new DateTimeOffset(2027, 3, 6, 6, 0, 0, TimeSpan.Zero));
        adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var zeroSession = await CreateSessionWithParticipantsAsync(factory, dbHelper, zeroDate, DailySessionStatus.Open, "مطعم السعيد", empExcess, empWithin);
        var empFreshTok1 = await LoginTokenAsync(client, empExcess.UserName!, StrongPassword);
        var empFreshTok2 = await LoginTokenAsync(client, empWithin.UserName!, StrongPassword);

        // EmpExcess creates a Draft; EmpWithin submits and then cancels before cutoff -> 0 confirmed, 0 pending!
        var zDraftRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empFreshTok1,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(withinItem.Id, 1, withinItem.Price)], null));
        Assert.Equal(HttpStatusCode.OK, zDraftRes.StatusCode);
        var zDraft = (await zDraftRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(zDraft.Id);

        var zCancOrd = await CreateSubmittedOrderAsync(client, dbHelper, empFreshTok2, (withinItem, 1));
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/cancel", empFreshTok2, new ConcurrencyCommandDto(zCancOrd.RowVersion))).StatusCode);

        time.SetUtcNow(new DateTimeOffset(2027, 3, 6, 8, 25, 0, TimeSpan.Zero));
        await CloseSessionAsync(factory, zeroSession.Id);

        var zeroPre = await GetSessionDetailAsync(client, adminToken, zeroSession.Id);
        Assert.True(zeroPre.CanCompleteZeroOrder);
        Assert.False(zeroPre.CanExport);

        // Restaurant export rejected on zero-order session -> 409 SESSION_EXPORT_NO_CONFIRMED_ORDERS
        var zeroExpFail = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{zeroSession.Id}/export", adminToken, new ConcurrencyCommandDto(zeroPre.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, zeroExpFail.StatusCode);
        Assert.Equal(ApiErrorCodes.ExportNoConfirmedOrders, (await ReadProblemAsync(zeroExpFail)).ErrorCode);

        // Positive deliveryFee or fabricated confirmation rejected -> 400
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{zeroSession.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.ZeroOrder, null, null, 200m, zeroPre.RowVersion))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{zeroSession.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.ZeroOrder, true, null, 0m, zeroPre.RowVersion))).StatusCode);

        // Valid ZeroOrder completion -> Status = Completed, ExportedAtUtc = null, all totals = 0, drafts/cancelled preserved!
        var zeroOkRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{zeroSession.Id}/complete", adminToken,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.ZeroOrder, null, null, 0m, zeroPre.RowVersion));
        Assert.Equal(HttpStatusCode.OK, zeroOkRes.StatusCode);
        var zeroDone = (await zeroOkRes.Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;

        Assert.Equal(DailySessionStatus.Completed, zeroDone.Status);
        Assert.Equal(0m, zeroDone.DeliveryFee);
        Assert.Equal(0m, zeroDone.TotalMealCost);
        Assert.Equal(0m, zeroDone.TotalCompanyFoodShare);
        Assert.Equal(0m, zeroDone.CompanyTotalCost);
        Assert.Equal(0m, zeroDone.GrandTotal);
        Assert.Null(zeroDone.ExportedAtUtc);
        Assert.Null(zeroDone.ExportedByUserId);
        Assert.Equal(1, zeroDone.DraftOrdersCount);
        Assert.Equal(1, zeroDone.CancelledOrdersCount);

        // Historical PDF download rejected for ZeroOrder Completed session -> 409 HISTORICAL_EXPORT_UNAVAILABLE
        var zeroPdfFail = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{zeroSession.Id}/export/pdf", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, zeroPdfFail.StatusCode);
        Assert.Equal(ApiErrorCodes.HistoricalExportUnavailable, (await ReadProblemAsync(zeroPdfFail)).ErrorCode);
    }

    [Fact]
    public async Task ExportAndCompletion_ConcurrentRaces_PreserveAtomicStateAndSingleAudits()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 3, 7, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time, accessTokenLifetimeMinutes: 240);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin1 = await dbHelper.CreateTestUserAsync("cr_ex1", StrongPassword, true, false, RoleNames.Admin);
        var admin2 = await dbHelper.CreateTestUserAsync("cr_ex2", StrongPassword, true, false, RoleNames.Admin);
        var deactAdmin = await dbHelper.CreateTestUserAsync("cr_ex3", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync("cr_emp", StrongPassword, true, false, RoleNames.Employee);

        var (_, withinItem, excessItem, _) = await SeedMenuAsync(factory, dbHelper);
        using var client = factory.CreateClient();
        var a1Token = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        var a2Token = await LoginTokenAsync(client, admin2.UserName!, StrongPassword);

        // Race 1 & 2: Two concurrent Exports AND Export vs Pending Approval Resolution on S1
        var s1 = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 3, 7), DailySessionStatus.Open, "مطعم السباق 1", emp);
        var empTok1 = await LoginTokenAsync(client, emp.UserName!, StrongPassword);
        _ = await ApproveOrderAsync(client, a1Token, await CreateSubmittedOrderAsync(client, dbHelper, empTok1, (excessItem, 1)));

        time.SetUtcNow(new DateTimeOffset(2027, 3, 7, 8, 15, 0, TimeSpan.Zero));
        await CloseSessionAsync(factory, s1.Id);
        var s1Det = await GetSessionDetailAsync(client, a1Token, s1.Id);

        var expRace = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s1.Id}/export", a1Token, new ConcurrencyCommandDto(s1Det.RowVersion)),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s1.Id}/export", a2Token, new ConcurrencyCommandDto(s1Det.RowVersion)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], expRace.Select(r => r.StatusCode).OrderBy(x => x).ToArray());

        // Race 3: Concurrent Completion vs Reversal on paid Exported session S1
        // First pay excess order, then race Complete vs Reverse -> strictly serialized on DailySession lock!
        await using (var sScope = factory.Services.CreateAsyncScope())
        {
            var sDb = sScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ord = await sDb.Orders.SingleAsync(o => o.DailyParticipant.DailySessionId == s1.Id);
            var collectRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{ord.Id}/collection", a1Token,
                new CollectOrderExcessRequestDto(Guid.NewGuid(), ord.OrderRevision, Convert.ToBase64String(ord.RowVersion), "paid before race"));
            Assert.Equal(HttpStatusCode.OK, collectRes.StatusCode);
            var payment = (await collectRes.Content.ReadFromJsonAsync<OrderPaymentOperationResultDto>(ContractJsonSerializerOptions.Default))!;

            s1Det = await GetSessionDetailAsync(client, a1Token, s1.Id);
            var cmpVsRev = await Task.WhenAll(
                SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s1.Id}/complete", a1Token,
                    new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 500m, s1Det.RowVersion)),
                SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/order-payments/{payment.Transaction.Id}/reverse", a2Token,
                    new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "race reverse")));

            // Only one may commit cleanly; the other MUST fail 409!
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], cmpVsRev.Select(r => r.StatusCode).OrderBy(x => x).ToArray());
        }

        // Race 4: Concurrent Complete vs Collect, Two concurrent Complete requests, & Complete vs Deactivation on S2
        var s2 = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 3, 8), DailySessionStatus.Closed, "مطعم السباق 2", emp);
        await using (var s2Scope = factory.Services.CreateAsyncScope())
        {
            var s2Db = s2Scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var part2 = await s2Db.DailyParticipants.SingleAsync(p => p.DailySessionId == s2.Id);
            var ord2 = new Order
            {
                DailyParticipantId = part2.Id,
                Status = OrderStatus.Confirmed,
                OrderRevision = 1,
                SubmittedAtUtc = time.GetUtcNow().UtcDateTime,
                Items = [new OrderItem { FoodItemId = withinItem.Id, FoodItemNameSnapshot = withinItem.Name, UnitSnapshot = withinItem.Unit, UnitPriceSnapshot = 2500m, Quantity = 1 }]
            };
            s2Db.Orders.Add(ord2);
            await s2Db.SaveChangesAsync();
            dbHelper.TrackOrder(ord2.Id);
        }

        time.SetUtcNow(new DateTimeOffset(2027, 3, 8, 8, 15, 0, TimeSpan.Zero));
        a1Token = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        a2Token = await LoginTokenAsync(client, admin2.UserName!, StrongPassword);
        var s2Det = await GetSessionDetailAsync(client, a1Token, s2.Id);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s2.Id}/export", a1Token, new ConcurrencyCommandDto(s2Det.RowVersion))).StatusCode);
        s2Det = await GetSessionDetailAsync(client, a1Token, s2.Id);

        var deactTok = await LoginTokenAsync(client, deactAdmin.UserName!, StrongPassword);
        var cmpRace = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s2.Id}/complete", a1Token,
                new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 0m, s2Det.RowVersion)),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s2.Id}/complete", a2Token,
                new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 0m, s2Det.RowVersion)),
            SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/employees/{deactAdmin.Id}/status", a1Token,
                new MasnadFood.Core.Contracts.Employees.SetEmployeeStatusRequestDto(false)),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s2.Id}/complete", deactTok,
                new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 0m, s2Det.RowVersion)));

        Assert.Equal(HttpStatusCode.OK, cmpRace[2].StatusCode);
        Assert.Equal(1, new[] { cmpRace[0], cmpRace[1], cmpRace[3] }.Count(r => r.StatusCode == HttpStatusCode.OK));

        // Race 5: Export vs Pending Approval Resolution & Complete vs Collect on S3
        time.SetUtcNow(new DateTimeOffset(2027, 3, 9, 6, 0, 0, TimeSpan.Zero));
        a1Token = await LoginTokenAsync(client, admin1.UserName!, StrongPassword);
        a2Token = await LoginTokenAsync(client, admin2.UserName!, StrongPassword);
        var empTok3 = await LoginTokenAsync(client, emp.UserName!, StrongPassword);
        var s3 = await CreateSessionWithParticipantsAsync(factory, dbHelper, new DateOnly(2027, 3, 9), DailySessionStatus.Open, "مطعم السباق 3", emp);
        var p3 = await CreateSubmittedOrderAsync(client, dbHelper, empTok3, (excessItem, 1));
        time.SetUtcNow(new DateTimeOffset(2027, 3, 9, 8, 15, 0, TimeSpan.Zero));
        await CloseSessionAsync(factory, s3.Id);
        var s3Det = await GetSessionDetailAsync(client, a1Token, s3.Id);

        var expVsApr = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s3.Id}/export", a1Token, new ConcurrencyCommandDto(s3Det.RowVersion)),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/approvals/{p3.Id}/approve", a2Token,
                new OrderApprovalDecisionRequestDto(p3.OrderRevision, "Concurrent approval", p3.RowVersion)));
        Assert.Equal(HttpStatusCode.OK, expVsApr[1].StatusCode);
        Assert.Contains(expVsApr[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });

        s3Det = await GetSessionDetailAsync(client, a1Token, s3.Id);
        if (s3Det.Status == DailySessionStatus.Closed)
        {
            Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s3.Id}/export", a1Token, new ConcurrencyCommandDto(s3Det.RowVersion))).StatusCode);
            s3Det = await GetSessionDetailAsync(client, a1Token, s3.Id);
        }

        // Complete vs Collect on unpaid Exported S3
        var p3Fresh = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{p3.Id}", a1Token))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        var cmpVsCol = await Task.WhenAll(
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/daily-sessions/{s3.Id}/complete", a1Token,
                new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 0m, s3Det.RowVersion)),
            SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/orders/{p3.Id}/collection", a2Token,
                new CollectOrderExcessRequestDto(Guid.NewGuid(), p3Fresh.OrderRevision, p3Fresh.RowVersion, "Concurrent collection")));
        Assert.Equal(HttpStatusCode.OK, cmpVsCol[1].StatusCode);
        Assert.Contains(cmpVsCol[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });

        // Verify exact audit counts on S1 & S2
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await verifyDb.AuditLogs.CountAsync(a => a.EntityType == nameof(DailySession) && a.EntityId == s1.Id.ToString() && a.Action == "DailySessionExported"));
        Assert.Equal(1, await verifyDb.AuditLogs.CountAsync(a => a.EntityType == nameof(DailySession) && a.EntityId == s2.Id.ToString() && a.Action == "DailySessionCompleted"));
        Assert.Equal(1, await verifyDb.AuditLogs.CountAsync(a => a.EntityType == nameof(DailySession) && a.EntityId == s3.Id.ToString() && a.Action == "DailySessionExported"));
    }
}

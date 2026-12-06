using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Features.Menu;
using MasnadFood.Api.Features.SystemSettings;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class DailySessionIntegrationTests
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

    // ==================== TIMEZONE, CONFIGURATION & WINDOW BOUNDARY TESTS ====================

    [Fact]
    public void TimezoneAndWindowEvaluator_HandlesAdenDateRolloverAndAllBoundaries()
    {
        // Unsupported timezone explicitly fails instead of fabricating offsets
        Assert.Throws<NotSupportedException>(() => CompanyTimeZoneHelper.ResolveCompanyTimeZone("Mars/Olympus"));

        // Asia/Aden is UTC+03:00: 2026-12-20T22:30:00Z => 2026-12-21 01:30:00 in Asia/Aden
        var fakeTime = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 20, 22, 30, 0, TimeSpan.Zero));
        var adenNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(fakeTime);
        Assert.Equal(new DateOnly(2026, 12, 21), adenNow.BusinessDate);
        Assert.Equal(new TimeOnly(1, 30, 0), adenNow.LocalTime);

        var incompleteSetting = new OrderingWindowEvaluator.SystemSettingEvalRow("Kitchen", 5000m, null, new TimeOnly(8, 0), new TimeOnly(10, 50));
        var unconfiguredEval = OrderingWindowEvaluator.EvaluatePure(adenNow.BusinessDate, adenNow.LocalTime, fakeTime.GetUtcNow(), incompleteSetting, null, true, false, null);
        Assert.Equal(SessionOperationalStatus.SystemNotConfigured, unconfiguredEval.CurrentSession.OperationalStatus);
        Assert.False(unconfiguredEval.CurrentSession.IsSystemConfigured);

        var zeroExcessSetting = new OrderingWindowEvaluator.SystemSettingEvalRow("Kitchen", 5000m, 0m, new TimeOnly(8, 0), new TimeOnly(11, 15));
        var session = new OrderingWindowEvaluator.DailySessionEvalRow(10, DailySessionStatus.Open, 5000m, 0m, new TimeOnly(8, 0), new TimeOnly(11, 15), "Kitchen");
        var participant = new OrderingWindowEvaluator.ParticipantOrderEvalRow(99, null, null);

        // Before opening (07:59:59) -> NotStarted
        var beforeOpen = OrderingWindowEvaluator.EvaluatePure(adenNow.BusinessDate, new TimeOnly(7, 59, 59), fakeTime.GetUtcNow(), zeroExcessSetting, session, true, false, participant);
        Assert.Equal(SessionOperationalStatus.NotStarted, beforeOpen.CurrentSession.OperationalStatus);
        Assert.False(beforeOpen.CurrentSession.CanOrder);

        // Exactly at opening (08:00:00) -> Open
        var atOpen = OrderingWindowEvaluator.EvaluatePure(adenNow.BusinessDate, new TimeOnly(8, 0, 0), fakeTime.GetUtcNow(), zeroExcessSetting, session, true, false, participant);
        Assert.Equal(SessionOperationalStatus.Open, atOpen.CurrentSession.OperationalStatus);
        Assert.True(atOpen.CurrentSession.CanOrder);
        Assert.Equal(0m, atOpen.CurrentSession.AllowedBudgetExcess);

        // One second before administratively changed closing (11:14:59) -> Open, RemainingSecondsToClose == 1
        var oneSecBefore = OrderingWindowEvaluator.EvaluatePure(adenNow.BusinessDate, new TimeOnly(11, 14, 59), fakeTime.GetUtcNow(), zeroExcessSetting, session, true, false, participant);
        Assert.Equal(SessionOperationalStatus.Open, oneSecBefore.CurrentSession.OperationalStatus);
        Assert.True(oneSecBefore.CurrentSession.CanOrder);
        Assert.Equal(1, oneSecBefore.CurrentSession.RemainingSecondsToClose);

        // Exactly at closing (11:15:00) while Status is still stale Open -> Closed operationally, Status stays Open!
        var atClose = OrderingWindowEvaluator.EvaluatePure(adenNow.BusinessDate, new TimeOnly(11, 15, 0), fakeTime.GetUtcNow(), zeroExcessSetting, session, true, false, participant);
        Assert.Equal(SessionOperationalStatus.Closed, atClose.CurrentSession.OperationalStatus);
        Assert.Equal(DailySessionStatus.Open, atClose.CurrentSession.Status);
        Assert.False(atClose.CurrentSession.IsOrderingOpenNow);
        Assert.False(atClose.CurrentSession.CanOrder);
        Assert.Equal(0, atClose.CurrentSession.RemainingSecondsToClose);

        // Overdue Scheduled session at/after ClosingTime -> MissedSession (NEVER NotStarted)
        var scheduledSession = new OrderingWindowEvaluator.DailySessionEvalRow(11, DailySessionStatus.Scheduled, 5000m, 0m, new TimeOnly(8, 0), new TimeOnly(11, 15), "Kitchen");
        var scheduledBeforeOpen = OrderingWindowEvaluator.EvaluatePure(adenNow.BusinessDate, new TimeOnly(7, 59, 59), fakeTime.GetUtcNow(), zeroExcessSetting, scheduledSession, true, false, participant);
        Assert.Equal(SessionOperationalStatus.NotStarted, scheduledBeforeOpen.CurrentSession.OperationalStatus);
        var scheduledAfterClose = OrderingWindowEvaluator.EvaluatePure(adenNow.BusinessDate, new TimeOnly(11, 15, 0), fakeTime.GetUtcNow(), zeroExcessSetting, scheduledSession, true, false, participant);
        Assert.Equal(SessionOperationalStatus.MissedSession, scheduledAfterClose.CurrentSession.OperationalStatus);
        Assert.False(scheduledAfterClose.CurrentSession.CanOrder);
    }

    // ==================== LIFECYCLE OPENING & ATOMICITY TESTS ====================

    [Fact]
    public async Task Opening_CreatesImmutableSnapshotWithUniqueAdminParticipationAndIdempotentConcurrency()
    {
        // 05:30:00Z = 08:30:00 Asia/Aden (2026-12-22)
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 22, 5, 30, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);

        var setting = await dbHelper.EnsureTestSystemSettingAsync();
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var st = await db.SystemSettings.SingleAsync(x => x.Id == SystemDefaults.SystemSettingId);
            st.DailyBudget = 5500m;
            st.AllowedBudgetExcess = 0m; // explicit zero
            st.OpeningTime = new TimeOnly(8, 0);
            st.ClosingTime = new TimeOnly(10, 50);
            st.RestaurantName = "Snapshot Initial Grill";
            await db.SaveChangesAsync();
            setting = st;
        }

        // Seed active Admin (holds Admin + Employee roles), active Employee (MustChangePassword = true), inactive Employee
        var admin = await dbHelper.CreateTestUserAsync("opn_adm", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin, RoleNames.Employee);
        var tempEmp = await dbHelper.CreateTestUserAsync("opn_emp", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Employee);
        var inactiveEmp = await dbHelper.CreateTestUserAsync("opn_inact", StrongPassword, isActive: false, mustChangePassword: false, RoleNames.Employee);

        // Concurrent opening across 2 parallel scopes
        SessionOpeningResult r1, r2;
        await using (var scope1 = factory.Services.CreateAsyncScope())
        await using (var scope2 = factory.Services.CreateAsyncScope())
        {
            var t1 = scope1.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().OpenTodaySessionAsync();
            var t2 = scope2.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().OpenTodaySessionAsync();
            var results = await Task.WhenAll(t1, t2);
            r1 = results[0];
            r2 = results[1];
        }

        var outcomes = new[] { r1.Outcome, r2.Outcome }.OrderBy(x => x).ToArray();
        Assert.Equal([SessionOpeningOutcome.Opened, SessionOpeningOutcome.AlreadyOpen], outcomes);
        var sessionId = r1.DailySessionId!.Value;
        dbHelper.TrackSession(sessionId);

        // Third repeated call is also idempotent
        await using (var s3 = factory.Services.CreateAsyncScope())
        {
            var r3 = await s3.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().OpenTodaySessionAsync();
            Assert.Equal(SessionOpeningOutcome.AlreadyOpen, r3.Outcome);
            Assert.Equal(0, r3.ParticipantsCreated);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var session = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
            Assert.Equal(DailySessionStatus.Open, session.Status);
            Assert.Equal(5500m, session.BasicBudget);
            Assert.Equal(0m, session.AllowedBudgetExcess);
            Assert.Equal("Snapshot Initial Grill", session.RestaurantName);
            Assert.Equal(time.GetUtcNow().UtcDateTime, session.OpenedAtUtc);

            var participants = await db.DailyParticipants.AsNoTracking().Where(p => p.DailySessionId == sessionId).ToListAsync();
            Assert.Single(participants, p => p.UserId == admin.Id); // Exactly 1 row despite holding Admin + Employee
            Assert.Single(participants, p => p.UserId == tempEmp.Id); // MustChangePassword receives participation
            Assert.DoesNotContain(participants, p => p.UserId == inactiveEmp.Id); // Inactive excluded

            // Audit event written once
            var audits = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == nameof(DailySession) && a.EntityId == sessionId.ToString() && a.Action == "DailySessionAutoOpened").ToListAsync();
            Assert.Single(audits);
            Assert.Equal(AuditActorType.System, audits[0].ActorType);
        }

        // Changing SystemSettings AFTER session is open must NOT alter open session snapshots
        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var updateSetRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/system-settings",
            adminToken,
            new UpdateSystemSettingRequestDto("Mosnad", "Changed Future Grill", null, 8000m, 1000m, new TimeOnly(7, 30), new TimeOnly(11, 30), Convert.ToBase64String(setting.RowVersion)));
        Assert.Equal(HttpStatusCode.OK, updateSetRes.StatusCode);

        var curRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions/current", adminToken);
        var curDto = (await curRes.Content.ReadFromJsonAsync<CurrentDailySessionDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal("Snapshot Initial Grill", curDto.RestaurantName);
        Assert.Equal(5500m, curDto.BasicBudget);
        Assert.Equal(0m, curDto.AllowedBudgetExcess);
        Assert.Equal(new TimeOnly(10, 50), curDto.ClosingTime);
    }

    private sealed class FaultOnSessionAuditInterceptor(string targetAction) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not null
                && eventData.Context.ChangeTracker.Entries<AuditLog>()
                    .Any(e => e.State == EntityState.Added && e.Entity.Action == targetAction))
            {
                throw new InvalidOperationException($"Simulated audit failure for {targetAction}.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task OpeningAndClosing_RollbackAtomically_WhenAuditPersistenceFails()
    {
        var openFault = new FaultOnSessionAuditInterceptor("DailySessionAutoOpened");
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 23, 6, 0, 0, TimeSpan.Zero));
        await using (var openFactory = new MasnadFoodApiFactory(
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
                        openFault);
                });
            }))
        {
            await using var helper = new SqlServerAuthTestHelper(openFactory.Services);
            _ = await helper.EnsureTestSystemSettingAsync();
            _ = await helper.CreateTestUserAsync("rb_emp", StrongPassword, true, false, RoleNames.Employee);

            await using var s = openFactory.Services.CreateAsyncScope();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                s.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().OpenTodaySessionAsync());

            await using var checkScope = openFactory.Services.CreateAsyncScope();
            var db = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.DailySessions.AnyAsync(d => d.BusinessDate == new DateOnly(2026, 12, 23)));
        }

        // Now test closing audit failure rollback
        var closeFault = new FaultOnSessionAuditInterceptor("DailySessionAutoClosed");
        await using var closeFactory = new MasnadFoodApiFactory(
            customTimeProvider: new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero)), // 11:00 Aden
            extraServices: services =>
            {
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>((sp, opts) =>
                {
                    opts.UseSqlServer(MasnadFoodApiFactory.TestConnectionString);
                    opts.AddInterceptors(
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.UtcTimestampSaveChangesInterceptor>(),
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.AppendOnlySaveChangesInterceptor>(),
                        closeFault);
                });
            });
        await using var helper2 = new SqlServerAuthTestHelper(closeFactory.Services);
        var openSession = await helper2.CreateTestDailySessionAsync(new DateOnly(2026, 12, 24), DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50));

        await using (var s = closeFactory.Services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                s.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync());
        }

        await using (var verify = closeFactory.Services.CreateAsyncScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reloaded = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == openSession.Id);
            Assert.Equal(DailySessionStatus.Open, reloaded.Status);
            Assert.Null(reloaded.ClosedAtUtc);
        }
    }

    // ==================== CONCURRENT AD-06 & OPENING/CLOSING COORDINATION ====================

    [Fact]
    public async Task SameDayEligibility_ConcurrentEmployeeCreationWithOpening_NeverOmitsNewEmployee()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 25, 5, 30, 0, TimeSpan.Zero)); // 08:30 Aden
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();
        var admin = await dbHelper.CreateTestUserAsync("adm_race", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var newEmpName = $"raceemp_{Guid.NewGuid():N}"[..16];

        // Execute Employee Creation concurrently with OpenTodaySessionAsync
        await using var lifecycleScope = factory.Services.CreateAsyncScope();
        var openTask = lifecycleScope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().OpenTodaySessionAsync();
        var createTask = SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/employees",
            adminToken,
            new CreateEmployeeRequestDto("Concurrent New Emp", newEmpName, "777222333", null, Gender.Male, RoleNames.Employee, StrongPassword));

        await Task.WhenAll(openTask, createTask);

        var openRes = await openTask;
        var createRes = await createTask;
        if (openRes.DailySessionId.HasValue)
        {
            dbHelper.TrackSession(openRes.DailySessionId.Value);
        }

        EmployeeDetailDto? createdEmp = null;
        if (createRes.IsSuccessStatusCode)
        {
            createdEmp = await createRes.Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default);
            if (createdEmp is not null)
            {
                dbHelper.TrackUser(createdEmp.Id);
            }
        }

        Assert.Equal(SessionOpeningOutcome.Opened, openRes.Outcome);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        Assert.NotNull(createdEmp);

        await using var checkScope = factory.Services.CreateAsyncScope();
        var db = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var partCount = await db.DailyParticipants.CountAsync(p => p.DailySessionId == openRes.DailySessionId && p.UserId == createdEmp.Id);
        Assert.Equal(1, partCount); // Neither missed nor duplicated!
    }

    // ==================== CLOSING & RECOVERY TESTS ====================

    [Fact]
    public async Task ClosingAndDowntimeRecovery_EnforceCutoffsPreserveOrdersAndRecoverSafely()
    {
        // 07:49:59Z = 10:49:59 Asia/Aden on 2026-12-26 (1s before cutoff)
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 26, 7, 49, 59, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var emp = await dbHelper.CreateTestUserAsync("cls_emp", StrongPassword, true, false, RoleNames.Employee);
        var emp2 = await dbHelper.CreateTestUserAsync("cls_emp2", StrongPassword, true, false, RoleNames.Employee);
        var emp3 = await dbHelper.CreateTestUserAsync("cls_emp3", StrongPassword, true, false, RoleNames.Employee);

        var pastOverdue = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 20), DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50));
        var todaySession = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 26), DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50));

        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var p1 = new DailyParticipant { DailySessionId = todaySession.Id, UserId = emp.Id, EmployeeFullNameSnapshot = emp.FullName };
            var p2 = new DailyParticipant { DailySessionId = todaySession.Id, UserId = emp2.Id, EmployeeFullNameSnapshot = emp2.FullName };
            var p3 = new DailyParticipant { DailySessionId = todaySession.Id, UserId = emp3.Id, EmployeeFullNameSnapshot = emp3.FullName };
            db.DailyParticipants.AddRange(p1, p2, p3);
            await db.SaveChangesAsync();

            db.Orders.AddRange(
                new Order { DailyParticipantId = p1.Id, Status = OrderStatus.Draft },
                new Order { DailyParticipantId = p2.Id, Status = OrderStatus.PendingApproval, SubmittedAtUtc = DateTime.UtcNow },
                new Order { DailyParticipantId = p3.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
            foreach (var o in await db.Orders.Where(x => x.DailyParticipant.DailySessionId == todaySession.Id).Select(x => x.Id).ToListAsync())
            {
                dbHelper.TrackOrder(o);
            }
        }

        // Before cutoff -> CloseTodaySessionAsync refuses cleanly
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var before = await s.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync();
            Assert.Equal(SessionClosingOutcome.BeforeCutoff, before.Outcome);
        }

        // Advance 1 second to 10:50:00 Asia/Aden -> concurrent closing produces 1 transition and preserves all order states
        time.Advance(TimeSpan.FromSeconds(1));
        await using (var s1 = factory.Services.CreateAsyncScope())
        await using (var s2 = factory.Services.CreateAsyncScope())
        {
            var cResults = await Task.WhenAll(
                s1.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync(),
                s2.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().CloseTodaySessionAsync());
            var cOutcomes = cResults.Select(x => x.Outcome).OrderBy(x => x).ToArray();
            Assert.Equal([SessionClosingOutcome.Closed, SessionClosingOutcome.AlreadyClosed], cOutcomes);
        }

        // Recovery closes past overdue Open session without creating missing historical sessions between Dec 21..25
        await using (var sRec = factory.Services.CreateAsyncScope())
        {
            var recovery = await sRec.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().ReconcileStartupAsync();
            var closedPast = Assert.Single(recovery.OverdueClosings, x => x.DailySessionId == pastOverdue.Id);
            Assert.Equal(SessionClosingOutcome.Closed, closedPast.Outcome);
            Assert.Equal(SessionOpeningOutcome.SessionNotOpenableState, recovery.TodayOpening.Outcome);

            var db = sRec.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.DailySessions.AnyAsync(d => d.BusinessDate > new DateOnly(2026, 12, 20) && d.BusinessDate < new DateOnly(2026, 12, 26)));

            // Draft, PendingApproval, and Confirmed orders preserved untouched
            var statuses = await db.Orders.AsNoTracking().Where(o => o.DailyParticipant.DailySessionId == todaySession.Id).Select(o => o.Status).ToListAsync();
            Assert.Contains(OrderStatus.Draft, statuses);
            Assert.Contains(OrderStatus.PendingApproval, statuses);
            Assert.Contains(OrderStatus.Confirmed, statuses);
        }

        // Recovery after cutoff when NO session exists for 2026-12-29 reports MissedSession and creates zero fabricated sessions/rosters
        time.SetUtcNow(new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.Zero)); // 12:00 Aden
        await using (var sMissed = factory.Services.CreateAsyncScope())
        {
            var missedRec = await sMissed.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().ReconcileStartupAsync();
            Assert.Equal(SessionOpeningOutcome.AfterClosingWindow, missedRec.TodayOpening.Outcome);
            Assert.True(missedRec.TodayIsMissedSession);
            var db = sMissed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.DailySessions.AnyAsync(d => d.BusinessDate == new DateOnly(2026, 12, 29)));
        }

        // Recovery after cutoff when an overdue Scheduled session exists for 2026-12-30 reports MissedSession with zero fabricated events/participants
        var overdueScheduled = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 30), DailySessionStatus.Scheduled, new TimeOnly(8, 0), new TimeOnly(10, 50));
        time.SetUtcNow(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero)); // 12:00 Aden
        await using (var sMissedScheduled = factory.Services.CreateAsyncScope())
        {
            var missedRec2 = await sMissedScheduled.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().ReconcileStartupAsync();
            Assert.Equal(SessionOpeningOutcome.AfterClosingWindow, missedRec2.TodayOpening.Outcome);
            Assert.True(missedRec2.TodayIsMissedSession);
            var db = sMissedScheduled.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reloadedScheduled = await db.DailySessions.AsNoTracking().SingleAsync(d => d.Id == overdueScheduled.Id);
            Assert.Equal(DailySessionStatus.Scheduled, reloadedScheduled.Status);
            Assert.Null(reloadedScheduled.OpenedAtUtc);
            Assert.False(await db.DailyParticipants.AnyAsync(p => p.DailySessionId == overdueScheduled.Id));
        }

        // Recovery inside valid window on 2026-12-27 (09:00 Aden) opens today's session using actual recovery UTC time
        time.SetUtcNow(new DateTimeOffset(2026, 12, 27, 6, 0, 0, TimeSpan.Zero));
        await using (var sRecOpen = factory.Services.CreateAsyncScope())
        {
            var recoveryOpen = await sRecOpen.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>().ReconcileStartupAsync();
            Assert.Equal(SessionOpeningOutcome.Opened, recoveryOpen.TodayOpening.Outcome);
            Assert.False(recoveryOpen.TodayIsMissedSession);
            dbHelper.TrackSession(recoveryOpen.TodayOpening.DailySessionId!.Value);
        }
    }

    // ==================== HTTP ENDPOINTS & FINANCIAL PROJECTION TESTS ====================

    [Fact]
    public async Task DailySessionsEndpoints_FinancialProjectionsLedgerChecksAndVisibility_WorkAccurately()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero)); // 09:00 Aden
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("fin_adm", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var empPaid = await dbHelper.CreateTestUserAsync("fin_ep1", StrongPassword, true, false, RoleNames.Employee);
        var empRev = await dbHelper.CreateTestUserAsync("fin_ep2", StrongPassword, true, false, RoleNames.Employee);
        var empIneligible = await dbHelper.CreateTestUserAsync("fin_noel", StrongPassword, true, false, RoleNames.Employee);

        // Today open session (empIneligible intentionally has NO DailyParticipant)
        var openToday = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 28), DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50));

        // Zero-order Closed session (AD-07 -> CanCompleteZeroOrder = true)
        var zeroOrderClosed = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 11), DailySessionStatus.Closed, new TimeOnly(8, 0), new TimeOnly(10, 50));

        // Second clean Exported session (empty) for clean paged list filtering
        var emptyExported = await dbHelper.CreateTestDailySessionAsync(
            new DateOnly(2026, 12, 11).AddDays(0) == new DateOnly(2026, 12, 11) ? new DateOnly(2026, 12, 10) : new DateOnly(2026, 12, 10),
            DailySessionStatus.Exported,
            new TimeOnly(8, 0),
            new TimeOnly(10, 50),
            s =>
            {
                s.DeliveryFee = 0m;
                s.ExportedAtUtc = DateTime.UtcNow;
                s.ExportedByUserId = admin.Id;
            });

        // Exported session with confirmed orders, reversals, pending approval, and historical item prices
        var richExported = await dbHelper.CreateTestDailySessionAsync(
            new DateOnly(2026, 12, 12),
            DailySessionStatus.Exported,
            new TimeOnly(8, 0),
            new TimeOnly(10, 50),
            s =>
            {
                s.DeliveryFee = 0m;
                s.ExportedAtUtc = DateTime.UtcNow;
                s.ExportedByUserId = admin.Id;
            });

        // Session with inconsistent payment ledger (net matches, but structural error!)
        var inconsistentSession = await dbHelper.CreateTestDailySessionAsync(
            new DateOnly(2026, 12, 13),
            DailySessionStatus.Exported,
            new TimeOnly(8, 0),
            new TimeOnly(10, 50),
            s =>
            {
                s.ExportedAtUtc = DateTime.UtcNow;
                s.ExportedByUserId = admin.Id;
            });

        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cat = new FoodCategory { Name = $"CatFin_{Guid.NewGuid():N}"[..16], IsActive = true };
            db.FoodCategories.Add(cat);
            await db.SaveChangesAsync();
            dbHelper.TrackCategory(cat.Id);

            var item = new FoodItem { FoodCategoryId = cat.Id, Name = $"Meal_{Guid.NewGuid():N}"[..16], Unit = "Plate", Price = 9999m, IsAvailable = true };
            db.FoodItems.Add(item);
            await db.SaveChangesAsync();
            dbHelper.TrackItem(item.Id);

            // Today participant for empPaid + empPaid's order
            var ptToday = new DailyParticipant { DailySessionId = openToday.Id, UserId = empPaid.Id, EmployeeFullNameSnapshot = empPaid.FullName };
            db.DailyParticipants.Add(ptToday);
            await db.SaveChangesAsync();
            var ordToday = new Order { DailyParticipantId = ptToday.Id, Status = OrderStatus.Draft };
            db.Orders.Add(ordToday);

            // richExported: set zero delivery fee explicitly; 1 Paid excess, 1 Unpaid (collection + reversal), 1 PendingApproval
            var re = await db.DailySessions.SingleAsync(x => x.Id == richExported.Id);
            re.DeliveryFee = 0m;
            re.ExportedAtUtc = DateTime.UtcNow;
            re.ExportedByUserId = admin.Id;

            var pExp1 = new DailyParticipant { DailySessionId = richExported.Id, UserId = empPaid.Id, EmployeeFullNameSnapshot = empPaid.FullName };
            var pExp2 = new DailyParticipant { DailySessionId = richExported.Id, UserId = empRev.Id, EmployeeFullNameSnapshot = empRev.FullName };
            var pExp3 = new DailyParticipant { DailySessionId = richExported.Id, UserId = admin.Id, EmployeeFullNameSnapshot = admin.FullName };
            db.DailyParticipants.AddRange(pExp1, pExp2, pExp3);
            await db.SaveChangesAsync();

            // Confirmed Order 1: Total = 5400 (5000 Company, 400 Employee) -> Paid
            var o1 = new Order { DailyParticipantId = pExp1.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = DateTime.UtcNow, Items = [new OrderItem { FoodItemId = item.Id, FoodItemNameSnapshot = item.Name, UnitSnapshot = item.Unit, UnitPriceSnapshot = 5400m, Quantity = 1 }] };
            // Confirmed Order 2: Total = 5300 (5000 Company, 300 Employee) -> Collected then Reversed => 0 collected, 300 outstanding!
            var o2 = new Order { DailyParticipantId = pExp2.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = DateTime.UtcNow, Items = [new OrderItem { FoodItemId = item.Id, FoodItemNameSnapshot = item.Name, UnitSnapshot = item.Unit, UnitPriceSnapshot = 5300m, Quantity = 1 }] };
            // PendingApproval Order 3: Total = 5500 -> MUST NOT count into financial obligations!
            var o3 = new Order { DailyParticipantId = pExp3.Id, Status = OrderStatus.PendingApproval, SubmittedAtUtc = DateTime.UtcNow, Items = [new OrderItem { FoodItemId = item.Id, FoodItemNameSnapshot = item.Name, UnitSnapshot = item.Unit, UnitPriceSnapshot = 5500m, Quantity = 1 }] };

            db.Orders.AddRange(o1, o2, o3);
            await db.SaveChangesAsync();
            dbHelper.TrackOrder(o1.Id);
            dbHelper.TrackOrder(o2.Id);
            dbHelper.TrackOrder(o3.Id);

            db.OrderApprovals.AddRange(
                new OrderApproval(o1.Id, 1, admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow, "Approved"),
                new OrderApproval(o2.Id, 1, admin.Id, ApprovalDecision.Approved, 5300m, 300m, DateTime.UtcNow, "Approved"));
            await db.SaveChangesAsync();

            var pay1 = OrderPayment.CreateCollection(Guid.NewGuid(), o1.Id, 1, 400m, admin.Id, DateTime.UtcNow);
            var pay2 = OrderPayment.CreateCollection(Guid.NewGuid(), o2.Id, 1, 300m, admin.Id, DateTime.UtcNow);
            db.OrderPayments.AddRange(pay1, pay2);
            await db.SaveChangesAsync();
            var rev2 = OrderPayment.CreateReversal(Guid.NewGuid(), o2.Id, 1, 300m, pay2.Id, admin.Id, DateTime.UtcNow, "Entered wrong amount");
            db.OrderPayments.Add(rev2);
            await db.SaveChangesAsync();

            // Inconsistent session: OrderRevision = 2, but payment exists for revision 1!
            var inc = await db.DailySessions.SingleAsync(x => x.Id == inconsistentSession.Id);
            inc.ExportedAtUtc = DateTime.UtcNow;
            inc.ExportedByUserId = admin.Id;
            var pInc = new DailyParticipant { DailySessionId = inconsistentSession.Id, UserId = empPaid.Id, EmployeeFullNameSnapshot = empPaid.FullName };
            db.DailyParticipants.Add(pInc);
            await db.SaveChangesAsync();
            var oInc = new Order { DailyParticipantId = pInc.Id, Status = OrderStatus.Confirmed, OrderRevision = 2, SubmittedAtUtc = DateTime.UtcNow, Items = [new OrderItem { FoodItemId = item.Id, FoodItemNameSnapshot = item.Name, UnitSnapshot = item.Unit, UnitPriceSnapshot = 5200m, Quantity = 1 }] };
            db.Orders.Add(oInc);
            await db.SaveChangesAsync();
            dbHelper.TrackOrder(oInc.Id);
            db.OrderPayments.Add(OrderPayment.CreateCollection(Guid.NewGuid(), oInc.Id, 1, 200m, admin.Id, DateTime.UtcNow));
            await db.SaveChangesAsync();
            dbHelper.TrackOrder(ordToday.Id);
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, empPaid.UserName!, StrongPassword);
        var ineligToken = await LoginTokenAsync(client, empIneligible.UserName!, StrongPassword);

        // Anonymous rejected
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/daily-sessions/current")).StatusCode);

        // Eligible employee sees current session + ONLY own order ID/status (zero DB writes)
        int sessCountBefore, partCountBefore;
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            sessCountBefore = await db.DailySessions.CountAsync();
            partCountBefore = await db.DailyParticipants.CountAsync();
        }

        var curEmp = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions/current", empToken)).Content.ReadFromJsonAsync<CurrentDailySessionDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(SessionOperationalStatus.Open, curEmp.OperationalStatus);
        Assert.True(curEmp.CanOrder);
        Assert.Equal(OrderStatus.Draft, curEmp.MyOrderStatus);
        Assert.NotNull(curEmp.MyOrderId);

        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(sessCountBefore, await db.DailySessions.CountAsync());
            Assert.Equal(partCountBefore, await db.DailyParticipants.CountAsync());
        }

        // Ineligible employee sees EmployeeNotEligible + null MyOrderId + full session lifecycle flags
        var curInelig = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions/current", ineligToken)).Content.ReadFromJsonAsync<CurrentDailySessionDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(SessionOperationalStatus.EmployeeNotEligible, curInelig.OperationalStatus);
        Assert.True(curInelig.SessionExists);
        Assert.True(curInelig.IsOrderingOpenNow);
        Assert.False(curInelig.CanOrder);
        Assert.True(curInelig.RemainingSecondsToClose > 0);
        Assert.Null(curInelig.MyOrderId);

        // Employee forbidden from admin listing & detail
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions", empToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{richExported.Id}", empToken)).StatusCode);

        // Invalid date range rejected, missing ID -> 404
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions?fromDate=2026-12-20&toDate=2026-12-01", adminToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions/999999", adminToken)).StatusCode);

        // Admin paged filtering across clean consistent sessions
        var pagedRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions?fromDate=2026-12-10&toDate=2026-12-12&status=Exported", adminToken);
        Assert.Equal(HttpStatusCode.OK, pagedRes.StatusCode);
        var paged = (await pagedRes.Content.ReadFromJsonAsync<PagedResponseDto<DailySessionSummaryDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(2, paged.TotalCount);

        // Detail checks: richExported (confirmed only, explicit zero delivery fee, reversals didn't inflate)
        var richDto = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{richExported.Id}", adminToken)).Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(2, richDto.ConfirmedOrdersCount);
        Assert.Equal(1, richDto.PendingApprovalOrdersCount);
        Assert.Equal(10700m, richDto.TotalMealCost); // 5400 + 5300 (excludes 5500 pending!)
        Assert.Equal(10000m, richDto.TotalCompanyFoodShare);
        Assert.Equal(700m, richDto.TotalEmployeeExcess);
        Assert.Equal(400m, richDto.TotalCollectedExcess);
        Assert.Equal(300m, richDto.TotalOutstandingExcess);
        Assert.Equal(1, richDto.PaidExcessOrdersCount);
        Assert.Equal(1, richDto.UnpaidExcessOrdersCount);
        Assert.Equal(0m, richDto.DeliveryFee);
        Assert.Equal(10000m, richDto.CompanyTotalCost);
        Assert.Equal(10700m, richDto.GrandTotal);
        Assert.False(richDto.CanCompleteNormal);

        // Zero-order Closed session (AD-07)
        var zeroDto = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{zeroOrderClosed.Id}", adminToken)).Content.ReadFromJsonAsync<DailySessionDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(zeroDto.CanCompleteZeroOrder);
        Assert.False(zeroDto.CanExport);
        Assert.Null(zeroDto.CompanyTotalCost); // Unknown delivery fee remains null
        Assert.Null(zeroDto.GrandTotal);

        // Inconsistent ledger session fails closed with 409 FINANCIAL_LEDGER_INCONSISTENT rather than exposing partial totals
        var incDetailRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/daily-sessions/{inconsistentSession.Id}", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, incDetailRes.StatusCode);
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, (await ReadProblemAsync(incDetailRes)).ErrorCode);

        var incPagedRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/daily-sessions?fromDate=2026-12-13&toDate=2026-12-13", adminToken);
        Assert.Equal(HttpStatusCode.Conflict, incPagedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, (await ReadProblemAsync(incPagedRes)).ErrorCode);

        await using (var projScope = factory.Services.CreateAsyncScope())
        {
            var proj = projScope.ServiceProvider.GetRequiredService<IDailySessionFinancialProjection>();
            var projMap = await proj.ProjectForSessionsAsync(
                [new SessionFinancialProjectionInput(inconsistentSession.Id, inconsistentSession.Status, inconsistentSession.BasicBudget, inconsistentSession.AllowedBudgetExcess, inconsistentSession.DeliveryFee)],
                CancellationToken.None);
            var incProj = projMap[inconsistentSession.Id];
            Assert.False(incProj.IsLedgerConsistent);
            Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, incProj.LedgerDiagnosticCode);
            Assert.Equal(0m, incProj.TotalCollectedExcess);
            Assert.False(incProj.CanExport);
            Assert.False(incProj.CanCompleteNormal);
            Assert.False(incProj.CanCompleteZeroOrder);
        }
    }

    // ==================== SENSITIVE MUTATION SECURITY REVIEW TEST ====================

    [Fact]
    public async Task AdminActorValidator_RejectsRevokedFingerprintMidTransaction()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var admin = await dbHelper.CreateTestUserAsync("adm_tv", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);

        await using var scope = factory.Services.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
        var fp = scope.ServiceProvider.GetRequiredService<ITokenVersionFingerprintService>();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();

        var trackedAdmin = await um.FindByIdAsync(admin.Id.ToString("D"));
        var oldTv = fp.ComputeFingerprint(admin.Id, trackedAdmin!.SecurityStamp);

        // Simulate authenticated HttpContext holding oldTv, while another request concurrently rotated SecurityStamp (e.g. logout)
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", admin.Id.ToString("D")),
                new Claim(SecurityPolicies.TokenVersionClaimType, oldTv)
            ], "Bearer"))
        };

        await um.UpdateSecurityStampAsync(trackedAdmin);

        var validator = scope.ServiceProvider.GetRequiredService<IAdminActorValidator>();
        var ex = await Assert.ThrowsAsync<UnauthorizedOperationException>(() =>
            validator.ValidateActingAdministratorInTransactionAsync(admin.Id, CancellationToken.None));
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, ex.ErrorCode);
    }
}

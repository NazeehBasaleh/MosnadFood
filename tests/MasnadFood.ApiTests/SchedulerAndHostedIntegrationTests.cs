using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.BackgroundJobs;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;
using Xunit.Abstractions;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class SchedulerAndHostedIntegrationTests(ITestOutputHelper output)
{
    private const string StrongPassword = "StrongPass!2026";

    private sealed class FaultOnceOnAuditActionInterceptor(string blockedAction) : SaveChangesInterceptor
    {
        private int _tripped;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is ApplicationDbContext db
                && db.ChangeTracker.Entries<AuditLog>().Any(e => e.State == EntityState.Added && e.Entity.Action == blockedAction)
                && Interlocked.CompareExchange(ref _tripped, 1, 0) == 0)
            {
                throw new TimeoutException($"Simulated transient failure persisting '{blockedAction}'.");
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

    private static async Task<(FoodCategory Cat, FoodItem WithinItem, FoodItem ExcessItem)> SeedMenuAsync(
        IServiceProvider services,
        SqlServerAuthTestHelper dbHelper)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var cat = new FoodCategory { Name = $"SchedCat_{suffix}", IsActive = true };
        db.FoodCategories.Add(cat);
        await db.SaveChangesAsync();
        dbHelper.TrackCategory(cat.Id);

        var withinItem = new FoodItem
        {
            FoodCategoryId = cat.Id,
            Name = $"شاورما_{suffix}",
            Unit = "سندوتش",
            Price = 2500m,
            IsAvailable = true
        };
        var excessItem = new FoodItem
        {
            FoodCategoryId = cat.Id,
            Name = $"زربيان_{suffix}",
            Unit = "نفر",
            Price = 5400m,
            IsAvailable = true
        };

        db.FoodItems.AddRange(withinItem, excessItem);
        await db.SaveChangesAsync();
        dbHelper.TrackItem(withinItem.Id);
        dbHelper.TrackItem(excessItem.Id);
        return (cat, withinItem, excessItem);
    }

    [Fact]
    public async Task HostedScheduler_AutomaticOpeningAndClosing_ExecutesViaRegisteredBackgroundServiceAndShutsDownCleanly()
    {
        // 07:59:50 Asia/Aden = 04:59:50 UTC on 2027-05-01
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 5, 1, 4, 59, 50, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 480,
            schedulerEnabled: true,
            schedulerPollingIntervalSeconds: 15);

        DailySessionSchedulerState schedulerState;
        await using (var dbHelper = new SqlServerAuthTestHelper(factory.Services))
        {
            _ = await dbHelper.EnsureTestSystemSettingAsync();

            var suffix = Guid.NewGuid().ToString("N")[..8];
            var admin = await dbHelper.CreateTestUserAsync($"hs_adm_{suffix}", StrongPassword, true, false, RoleNames.Admin);
            var activeEmp = await dbHelper.CreateTestUserAsync($"hs_emp_{suffix}", StrongPassword, true, false, RoleNames.Employee);
            var pendingEmp = await dbHelper.CreateTestUserAsync($"hs_pnd_{suffix}", StrongPassword, true, false, RoleNames.Employee);
            var inactiveEmp = await dbHelper.CreateTestUserAsync($"hs_ina_{suffix}", StrongPassword, false, false, RoleNames.Employee);
            var (_, withinItem, excessItem) = await SeedMenuAsync(factory.Services, dbHelper);

            // Creating the client starts the ASP.NET Core generic host & DailySessionScheduler BackgroundService
            using var client = factory.CreateClient();
            schedulerState = factory.Services.GetRequiredService<DailySessionSchedulerState>();
            await WaitUntilAsync(() => schedulerState.GetSnapshot().TotalIterations >= 1 && time.PendingTimerCount >= 1);

            // Before 08:00:00 -> no DailySession created yet
            var businessDate = new DateOnly(2027, 5, 1);
            await using (var s0 = factory.Services.CreateAsyncScope())
            {
                var db = s0.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Assert.Null(await db.DailySessions.SingleOrDefaultAsync(x => x.BusinessDate == businessDate));
            }

            // Advance clock directly to 08:00:05 Asia/Aden -> hosted scheduler automatically opens session WITHOUT HTTP trigger
            time.SetUtcNow(new DateTimeOffset(2027, 5, 1, 5, 0, 5, TimeSpan.Zero));
            await WaitUntilAsync(() => schedulerState.GetSnapshot().LastSafeOutcome?.Contains("Opened", StringComparison.Ordinal) == true && time.PendingTimerCount >= 1);

            DailySession openedSession;
            await using (var s1 = factory.Services.CreateAsyncScope())
            {
                var db = s1.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                openedSession = await db.DailySessions
                    .Include(x => x.Participants)
                    .SingleAsync(x => x.BusinessDate == businessDate);
                dbHelper.TrackSession(openedSession.Id);

                Assert.Equal(DailySessionStatus.Open, openedSession.Status);
                Assert.Equal(new TimeOnly(8, 0), openedSession.OpeningTime);
                Assert.Equal(new TimeOnly(10, 50), openedSession.ClosingTime);
                Assert.Contains(openedSession.Participants, p => p.UserId == admin.Id);
                Assert.Contains(openedSession.Participants, p => p.UserId == activeEmp.Id);
                Assert.Contains(openedSession.Participants, p => p.UserId == pendingEmp.Id);
                Assert.DoesNotContain(openedSession.Participants, p => p.UserId == inactiveEmp.Id);

                var openAudit = await db.AuditLogs.SingleAsync(a =>
                    a.EntityType == nameof(DailySession)
                    && a.EntityId == openedSession.Id.ToString()
                    && a.Action == "DailySessionAutoOpened");
                Assert.Equal(AuditActorType.System, openAudit.ActorType);
                Assert.Null(openAudit.ActorUserId);
            }

            // Place Draft (activeEmp), PendingApproval (pendingEmp), and Confirmed (admin) orders before cutoff
            var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
            var activeEmpToken = await LoginTokenAsync(client, activeEmp.UserName!, StrongPassword);
            var pendingEmpToken = await LoginTokenAsync(client, pendingEmp.UserName!, StrongPassword);

            var draftRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", activeEmpToken,
                new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(withinItem.Id, 1, withinItem.Price)], null));
            var draftDto = (await draftRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
            dbHelper.TrackOrder(draftDto.Id);

            var pndUpsert = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", pendingEmpToken,
                new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(excessItem.Id, 1, excessItem.Price)], null)))
                .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
            dbHelper.TrackOrder(pndUpsert!.Id);
            Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", pendingEmpToken,
                new SubmitMyTodayOrderRequestDto(pndUpsert.RowVersion))).StatusCode);

            var admUpsert = await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", adminToken,
                new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(withinItem.Id, 1, withinItem.Price)], null)))
                .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default);
            dbHelper.TrackOrder(admUpsert!.Id);
            Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", adminToken,
                new SubmitMyTodayOrderRequestDto(admUpsert.RowVersion))).StatusCode);

            // Advance clock to exact cutoff 10:50:00 Asia/Aden (07:50:00Z) -> hosted scheduler closes session cleanly
            time.SetUtcNow(new DateTimeOffset(2027, 5, 1, 7, 50, 0, TimeSpan.Zero));
            await WaitUntilAsync(() => schedulerState.GetSnapshot().LastSafeOutcome?.Contains("Closed(1)", StringComparison.Ordinal) == true && time.PendingTimerCount >= 1);

            await using (var s2 = factory.Services.CreateAsyncScope())
            {
                var db = s2.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var closed = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == openedSession.Id);
                Assert.Equal(DailySessionStatus.Closed, closed.Status);
                Assert.NotNull(closed.ClosedAtUtc);

                // Draft stays Draft, PendingApproval stays PendingApproval, Confirmed stays Confirmed
                var statuses = await db.Orders.AsNoTracking()
                    .Where(o => o.DailyParticipant.DailySessionId == openedSession.Id)
                    .ToDictionaryAsync(o => o.Id, o => o.Status);
                Assert.Equal(OrderStatus.Draft, statuses[draftDto.Id]);
                Assert.Equal(OrderStatus.PendingApproval, statuses[pndUpsert.Id]);
                Assert.Equal(OrderStatus.Confirmed, statuses[admUpsert.Id]);

                Assert.Single(await db.AuditLogs.AsNoTracking().Where(a =>
                    a.EntityType == nameof(DailySession)
                    && a.EntityId == openedSession.Id.ToString()
                    && a.Action == "DailySessionAutoClosed").ToListAsync());
            }

            // Post-cutoff mutation rejected independently
            var lateSubmit = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", activeEmpToken,
                new SubmitMyTodayOrderRequestDto(draftDto.RowVersion));
            Assert.Equal(HttpStatusCode.Conflict, lateSubmit.StatusCode);

            // Health checks
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/health/live")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/health/ready")).StatusCode);
            var hcService = factory.Services.GetRequiredService<HealthCheckService>();
            Assert.Equal(HealthStatus.Healthy, (await hcService.CheckHealthAsync()).Status);
        }

        // Dispose host AFTER dbHelper cleanup completes cleanly -> verify graceful shutdown state
        await factory.DisposeAsync();
        var stopSnap = schedulerState.GetSnapshot();
        Assert.NotNull(stopSnap.StoppedAtUtc);
        Assert.Equal(0, stopSnap.ConsecutiveFailures);
    }

    [Fact]
    public async Task MultiInstanceHostedSchedulers_ConcurrentStartupAndCutoffs_ProduceExactSingleSessionAndAuditTrail()
    {
        var timeA = new MutableTestTimeProvider(new DateTimeOffset(2027, 5, 2, 5, 30, 0, TimeSpan.Zero)); // 08:30 Aden
        var timeB = new MutableTestTimeProvider(new DateTimeOffset(2027, 5, 2, 5, 30, 0, TimeSpan.Zero));

        await using var factoryA = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: timeA,
            schedulerEnabled: true,
            schedulerPollingIntervalSeconds: 15);
        await using var factoryB = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: timeB,
            schedulerEnabled: true,
            schedulerPollingIntervalSeconds: 15);

        await using var dbHelper = new SqlServerAuthTestHelper(factoryA.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        _ = await dbHelper.CreateTestUserAsync($"mi_u1_{suffix}", StrongPassword, true, false, RoleNames.Employee);
        _ = await dbHelper.CreateTestUserAsync($"mi_u2_{suffix}", StrongPassword, true, false, RoleNames.Admin);

        // Launch both API hosts concurrently -> both run ReconcileStartupAsync against the same SQL Server DB
        using var clientA = factoryA.CreateClient();
        using var clientB = factoryB.CreateClient();

        var stateA = factoryA.Services.GetRequiredService<DailySessionSchedulerState>();
        var stateB = factoryB.Services.GetRequiredService<DailySessionSchedulerState>();

        await WaitUntilAsync(() =>
            stateA.GetSnapshot().TotalIterations >= 1
            && stateB.GetSnapshot().TotalIterations >= 1
            && timeA.PendingTimerCount >= 1
            && timeB.PendingTimerCount >= 1);

        var date = new DateOnly(2027, 5, 2);
        DailySession session;
        await using (var s1 = factoryA.Services.CreateAsyncScope())
        {
            var db = s1.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            session = await db.DailySessions.Include(x => x.Participants).SingleAsync(x => x.BusinessDate == date);
            dbHelper.TrackSession(session.Id);

            Assert.Equal(DailySessionStatus.Open, session.Status);
            Assert.Equal(session.Participants.Select(p => p.UserId).Distinct().Count(), session.Participants.Count);
            Assert.Single(await db.AuditLogs.Where(a =>
                a.EntityType == nameof(DailySession)
                && a.EntityId == session.Id.ToString()
                && a.Action == "DailySessionAutoOpened").ToListAsync());
        }

        // Advance both instances across 10:50:00 cutoff concurrently
        var closeUtc = new DateTimeOffset(2027, 5, 2, 7, 50, 5, TimeSpan.Zero);
        timeA.SetUtcNow(closeUtc);
        timeB.SetUtcNow(closeUtc);

        await WaitUntilAsync(() =>
            stateA.GetSnapshot().TotalIterations >= 2
            && stateB.GetSnapshot().TotalIterations >= 2
            && timeA.PendingTimerCount >= 1
            && timeB.PendingTimerCount >= 1);

        await using (var s2 = factoryA.Services.CreateAsyncScope())
        {
            var db = s2.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reloaded = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == session.Id);
            Assert.Equal(DailySessionStatus.Closed, reloaded.Status);
            Assert.Single(await db.AuditLogs.AsNoTracking().Where(a =>
                a.EntityType == nameof(DailySession)
                && a.EntityId == session.Id.ToString()
                && a.Action == "DailySessionAutoClosed").ToListAsync());
        }

        Assert.Equal(0, stateA.GetSnapshot().ConsecutiveFailures);
        Assert.Equal(0, stateB.GetSnapshot().ConsecutiveFailures);
    }

    [Fact]
    public async Task SchedulerDowntimeRecovery_MissingPastDays_ScheduledPastCutoff_OverdueOpenSession_AndIncompleteSettings()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 5, 5, 8, 5, 0, TimeSpan.Zero)); // 11:05 Aden (after cutoff!)
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var emp = await dbHelper.CreateTestUserAsync($"dr_emp_{suffix}", StrongPassword, true, false, RoleNames.Employee);
        var (_, withinItem, _) = await SeedMenuAsync(factory.Services, dbHelper);

        // Overdue Open session from yesterday (2027-05-04) with existing participant + submitted order
        var overdueSession = await dbHelper.CreateTestDailySessionAsync(
            new DateOnly(2027, 5, 4), DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50),
            s => s.OpenedAtUtc = new DateTime(2027, 5, 4, 5, 0, 0, DateTimeKind.Utc));

        await using (var seedScope = factory.Services.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var p = new DailyParticipant { DailySessionId = overdueSession.Id, UserId = emp.Id, EmployeeFullNameSnapshot = emp.FullName };
            db.DailyParticipants.Add(p);
            await db.SaveChangesAsync();

            var order = new Order
            {
                DailyParticipantId = p.Id,
                Status = OrderStatus.Confirmed,
                OrderRevision = 1,
                SubmittedAtUtc = new DateTime(2027, 5, 4, 6, 0, 0, DateTimeKind.Utc)
            };
            order.Items.Add(new OrderItem
            {
                FoodItemId = withinItem.Id,
                FoodItemNameSnapshot = withinItem.Name,
                UnitSnapshot = withinItem.Unit,
                UnitPriceSnapshot = withinItem.Price,
                Quantity = 1
            });
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            dbHelper.TrackOrder(order.Id);
        }

        // Scheduled session today (2027-05-05) past 10:50 cutoff -> MUST remain Scheduled / MissedSession (never fabricated!)
        var scheduledToday = await dbHelper.CreateTestDailySessionAsync(
            new DateOnly(2027, 5, 5), DailySessionStatus.Scheduled, new TimeOnly(8, 0), new TimeOnly(10, 50));

        await using (var runScope = factory.Services.CreateAsyncScope())
        {
            var lifecycle = runScope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();
            var recovery = await lifecycle.ReconcileStartupAsync();

            var closedPrev = Assert.Single(recovery.OverdueClosings);
            Assert.Equal(SessionClosingOutcome.Closed, closedPrev.Outcome);
            Assert.Equal(new DateOnly(2027, 5, 4), closedPrev.BusinessDate);
            Assert.Equal(SessionOpeningOutcome.AfterClosingWindow, recovery.TodayOpening.Outcome);
            Assert.True(recovery.TodayIsMissedSession);
        }

        await using (var verifyScope = factory.Services.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var closed = await db.DailySessions.AsNoTracking().SingleAsync(s => s.Id == overdueSession.Id);
            Assert.Equal(DailySessionStatus.Closed, closed.Status);
            Assert.Equal(time.GetUtcNow().UtcDateTime, closed.ClosedAtUtc);

            var missedScheduled = await db.DailySessions.AsNoTracking().SingleAsync(s => s.Id == scheduledToday.Id);
            Assert.Equal(DailySessionStatus.Scheduled, missedScheduled.Status);
            Assert.Empty(await db.DailyParticipants.Where(p => p.DailySessionId == scheduledToday.Id).ToListAsync());

            // Past missing date 2027-05-03 was NEVER backfilled
            Assert.Null(await db.DailySessions.SingleOrDefaultAsync(s => s.BusinessDate == new DateOnly(2027, 5, 3)));
        }

        // Next morning 2027-05-06 with incomplete settings -> skipped safely; once updated with 0 AllowedBudgetExcess -> opens cleanly!
        time.SetUtcNow(new DateTimeOffset(2027, 5, 6, 5, 10, 0, TimeSpan.Zero));
        await using (var incScope = factory.Services.CreateAsyncScope())
        {
            var db = incScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settings = await db.SystemSettings.SingleAsync(s => s.Id == SystemDefaults.SystemSettingId);
            settings.AllowedBudgetExcess = null; // Incomplete
            await db.SaveChangesAsync();

            var lifecycle = incScope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();
            var skipped = await lifecycle.OpenTodaySessionAsync();
            Assert.Equal(SessionOpeningOutcome.SystemNotConfigured, skipped.Outcome);
            Assert.Null(await db.DailySessions.SingleOrDefaultAsync(s => s.BusinessDate == new DateOnly(2027, 5, 6)));

            // Now set explicit 0 allowed excess and re-run
            settings.AllowedBudgetExcess = 0m;
            await db.SaveChangesAsync();
            var openedZeroExcess = await lifecycle.OpenTodaySessionAsync();
            Assert.Equal(SessionOpeningOutcome.Opened, openedZeroExcess.Outcome);
            dbHelper.TrackSession(openedZeroExcess.DailySessionId!.Value);

            var zeroSession = await db.DailySessions.AsNoTracking().SingleAsync(s => s.Id == openedZeroExcess.DailySessionId.Value);
            Assert.Equal(0m, zeroSession.AllowedBudgetExcess);
        }
    }

    [Fact]
    public async Task SchedulerFaultRollbackAndConcurrentMutations_PreserveConsistencyWithoutDuplicates()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2027, 5, 7, 5, 15, 0, TimeSpan.Zero)); // 08:15 Aden
        var faultInterceptor = new FaultOnceOnAuditActionInterceptor("DailySessionAutoOpened");

        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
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
                        faultInterceptor);
                });
            });

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = await dbHelper.CreateTestUserAsync($"cf_adm_{suffix}", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"cf_emp_{suffix}", StrongPassword, true, false, RoleNames.Employee);
        var (_, withinItem, _) = await SeedMenuAsync(factory.Services, dbHelper);

        // Attempt 1 trips faultInterceptor on DailySessionAutoOpened -> rolls back completely (zero partial rows)
        try
        {
            await using var sFail = factory.Services.CreateAsyncScope();
            var lifecycle = sFail.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();
            await Assert.ThrowsAsync<TimeoutException>(() => lifecycle.OpenTodaySessionAsync());
        }
        finally
        {
            await using var sCleanup = factory.Services.CreateAsyncScope();
            var dbCleanup = sCleanup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var leaked = await dbCleanup.DailySessions.AsNoTracking().SingleOrDefaultAsync(s => s.BusinessDate == new DateOnly(2027, 5, 7));
            if (leaked is not null) dbHelper.TrackSession(leaked.Id);
        }

        var date = new DateOnly(2027, 5, 7);
        await using (var sVerify = factory.Services.CreateAsyncScope())
        {
            var db = sVerify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Null(await db.DailySessions.SingleOrDefaultAsync(s => s.BusinessDate == date));
        }

        // Retry Attempt 2 succeeds cleanly -> updates settings after open -> session retains original snapshots
        await using (var sOk = factory.Services.CreateAsyncScope())
        {
            var lifecycle = sOk.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();
            var res = await lifecycle.OpenTodaySessionAsync();
            Assert.Equal(SessionOpeningOutcome.Opened, res.Outcome);
            dbHelper.TrackSession(res.DailySessionId!.Value);
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        // Admin mutates SystemSettings ClosingTime to 09:30 after session already opened -> open session keeps 10:50 snapshot!
        var curSettings = await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/system-settings", adminToken))
            .Content.ReadFromJsonAsync<SystemSettingDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken,
            new UpdateSystemSettingRequestDto(
                curSettings!.CompanyName, curSettings.RestaurantName!, curSettings.RestaurantPhone,
                curSettings.DailyBudget, curSettings.AllowedBudgetExcess, new TimeOnly(8, 0), new TimeOnly(9, 30), curSettings.RowVersion))).StatusCode);

        // Advance to 09:45 Aden (past updated setting 09:30, STILL BEFORE open session snapshot 10:50!)
        time.SetUtcNow(new DateTimeOffset(2027, 5, 7, 6, 45, 0, TimeSpan.Zero));
        var upsertRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(withinItem.Id, 1, withinItem.Price)], null));
        Assert.Equal(HttpStatusCode.OK, upsertRes.StatusCode);
        var draft = (await upsertRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        // Concurrent submit vs CloseOverdueOpenSessionsAsync at cutoff
        time.SetUtcNow(new DateTimeOffset(2027, 5, 7, 7, 50, 0, TimeSpan.Zero)); // 10:50 cutoff reached!
        await using var sClose = factory.Services.CreateAsyncScope();
        var lifecycleClose = sClose.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();
        var closeTask = lifecycleClose.CloseSessionForDateAsync(date);
        var submitTask = SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", empToken,
            new SubmitMyTodayOrderRequestDto(draft.RowVersion));

        await Task.WhenAll(closeTask, submitTask);
        Assert.Equal(SessionClosingOutcome.Closed, (await closeTask).Outcome);
        Assert.Equal(HttpStatusCode.Conflict, (await submitTask).StatusCode);
    }

    [Fact]
    public async Task ReportLockContentionBenchmark_366DayPeriodReport_MeasuresLatencyAndConcurrentMutations()
    {
        var anchorDate = new DateOnly(2028, 12, 31);
        var fromDate = new DateOnly(2028, 1, 1); // Exact 366 calendar days (leap year) isolated from 2027 test fixtures!
        var time = new MutableTestTimeProvider(new DateTimeOffset(2028, 12, 31, 6, 0, 0, TimeSpan.Zero)); // 09:00 Aden

        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            customTimeProvider: time,
            accessTokenLifetimeMinutes: 240);

        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = await dbHelper.CreateTestUserAsync($"pf_adm_{suffix}", StrongPassword, true, false, RoleNames.Admin);
        var emp = await dbHelper.CreateTestUserAsync($"pf_emp_{suffix}", StrongPassword, true, false, RoleNames.Employee);
        var (_, withinItem, _) = await SeedMenuAsync(factory.Services, dbHelper);

        // Seed 365 Completed historical sessions + 1 active Open session (today = 2027-12-31)
        await using (var seedScope = factory.Services.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sessions = new List<DailySession>(366);
            for (var d = fromDate; d <= anchorDate; d = d.AddDays(1))
            {
                var isToday = d == anchorDate;
                sessions.Add(new DailySession
                {
                    BusinessDate = d,
                    Status = isToday ? DailySessionStatus.Open : DailySessionStatus.Completed,
                    BasicBudget = 5000m,
                    AllowedBudgetExcess = 500m,
                    OpeningTime = new TimeOnly(8, 0),
                    ClosingTime = new TimeOnly(10, 50),
                    RestaurantName = "Benchmark Kitchen",
                    OpenedAtUtc = d.ToDateTime(new TimeOnly(5, 0), DateTimeKind.Utc),
                    ClosedAtUtc = isToday ? null : d.ToDateTime(new TimeOnly(7, 50), DateTimeKind.Utc),
                    ExportedAtUtc = isToday ? null : d.ToDateTime(new TimeOnly(8, 0), DateTimeKind.Utc),
                    ExportedByUserId = isToday ? null : admin.Id,
                    CompletedAtUtc = isToday ? null : d.ToDateTime(new TimeOnly(8, 30), DateTimeKind.Utc),
                    CompletedByUserId = isToday ? null : admin.Id,
                    DeliveryFee = isToday ? null : 500m
                });
            }

            db.DailySessions.AddRange(sessions);
            await db.SaveChangesAsync();
            foreach (var s in sessions) dbHelper.TrackSession(s.Id);

            var participants = sessions.Select(s => new DailyParticipant
            {
                DailySessionId = s.Id,
                UserId = emp.Id,
                EmployeeFullNameSnapshot = emp.FullName
            }).ToList();
            db.DailyParticipants.AddRange(participants);
            await db.SaveChangesAsync();

            var historicalOrders = new List<Order>(365);
            for (var i = 0; i < 365; i++)
            {
                var p = participants[i];
                var d = sessions[i].BusinessDate;
                var o = new Order
                {
                    DailyParticipantId = p.Id,
                    Status = OrderStatus.Confirmed,
                    OrderRevision = 1,
                    SubmittedAtUtc = d.ToDateTime(new TimeOnly(5, 30), DateTimeKind.Utc)
                };
                o.Items.Add(new OrderItem
                {
                    FoodItemId = withinItem.Id,
                    FoodItemNameSnapshot = withinItem.Name,
                    UnitSnapshot = withinItem.Unit,
                    UnitPriceSnapshot = 2500m,
                    Quantity = 1
                });
                historicalOrders.Add(o);
            }

            db.Orders.AddRange(historicalOrders);
            await db.SaveChangesAsync();
            foreach (var o in historicalOrders) dbHelper.TrackOrder(o.Id);
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        // 1. Measure baseline 366-day PeriodFinancialReport latency
        var swReport = Stopwatch.StartNew();
        var reportRes = await SendWithBearerAsync(client, HttpMethod.Get,
            $"/api/v1/reports/period-financial?fromDate={fromDate:yyyy-MM-dd}&toDate={anchorDate:yyyy-MM-dd}", adminToken);
        swReport.Stop();
        Assert.Equal(HttpStatusCode.OK, reportRes.StatusCode);
        var report = await reportRes.Content.ReadFromJsonAsync<PeriodFinancialReportDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(366, report!.SessionsCount);
        Assert.Equal(365, report.ConfirmedOrdersCount);

        // 2. Measure concurrent 366-day report vs employee order submission + scheduler tick latency
        var swConcurrent = Stopwatch.StartNew();
        using var orderClient = factory.CreateClient();
        await using var schedScope = factory.Services.CreateAsyncScope();
        var lifecycle = schedScope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();

        var reportTask = SendWithBearerAsync(client, HttpMethod.Get,
            $"/api/v1/reports/period-financial?fromDate={fromDate:yyyy-MM-dd}&toDate={anchorDate:yyyy-MM-dd}", adminToken);

        var swOrder = Stopwatch.StartNew();
        var orderTask = SendWithBearerAsync(orderClient, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(withinItem.Id, 1, withinItem.Price)], null));

        var swSched = Stopwatch.StartNew();
        var schedTask = lifecycle.ReconcileStartupAsync();

        await Task.WhenAll(reportTask, orderTask, schedTask);
        swConcurrent.Stop();
        swOrder.Stop();
        swSched.Stop();

        var concurrentOrderRes = await orderTask;
        Assert.Equal(HttpStatusCode.OK, concurrentOrderRes.StatusCode);
        var createdOrder = (await concurrentOrderRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(createdOrder.Id);
        Assert.Equal(HttpStatusCode.OK, (await reportTask).StatusCode);

        output.WriteLine(
            $"366-Day Benchmark (SQL Server): ReportOnly={swReport.ElapsedMilliseconds}ms, ConcurrentReport+Order+Scheduler Total={swConcurrent.ElapsedMilliseconds}ms, OrderMutation={swOrder.ElapsedMilliseconds}ms, SchedulerIteration={swSched.ElapsedMilliseconds}ms");

        Assert.True(swReport.ElapsedMilliseconds < 5000);
        Assert.True(swOrder.ElapsedMilliseconds < 5000);
        Assert.True(swSched.ElapsedMilliseconds < 5000);
    }
}

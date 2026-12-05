using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;
using MasnadFood.EF.Extensions;
using MasnadFood.EF.Seed;

var testConnectionString = Environment.GetEnvironmentVariable("MASNADFOOD_TEST_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(testConnectionString))
{
    Console.Error.WriteLine(
        "ERROR: Set 'MASNADFOOD_TEST_CONNECTION_STRING' targeting the isolated 'MasnadFood_Test' database.");
    return 1;
}

var csb = new SqlConnectionStringBuilder(testConnectionString);
if (!string.Equals(csb.InitialCatalog, "MasnadFood_Test", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine(
        $"SAFETY ABORT: Database tests may only execute against 'MasnadFood_Test', but got '{csb.InitialCatalog}'.");
    return 2;
}

var fakeTime = new MutableFakeTimeProvider(new DateTimeOffset(2026, 12, 5, 7, 0, 0, TimeSpan.Zero));
using var provider = BuildServices(testConnectionString, fakeTime);

// Additional Seeding Validation (idempotency & preserving admin modifications)
Console.WriteLine("=== ADDITIONAL SEEDING VALIDATION (MasnadFood_Test) ===");
{
    using var sScope = provider.CreateScope();
    var sDb = sScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var seeder = sScope.ServiceProvider.GetRequiredService<DatabaseSeeder>();

    await seeder.SeedAsync();
    await seeder.SeedAsync();
    var roleCount = await sDb.Roles.CountAsync();
    var settingCount = await sDb.SystemSettings.CountAsync();
    Console.WriteLine($"TEST_SEED_TWICE: Roles={roleCount}, Settings={settingCount}");

    var setting = await sDb.SystemSettings.SingleAsync(x => x.Id == SystemDefaults.SystemSettingId);
    setting.DailyBudget = 6500m;
    setting.AllowedBudgetExcess = 1000m;
    setting.OpeningTime = new TimeOnly(8, 0);
    setting.RestaurantName = "Test Restaurant";
    await sDb.SaveChangesAsync();

    await seeder.SeedAsync();
    sDb.ChangeTracker.Clear();
    var afterReseed = await sDb.SystemSettings.AsNoTracking().SingleAsync(x => x.Id == SystemDefaults.SystemSettingId);
    var preserved = afterReseed.DailyBudget == 6500m
        && afterReseed.AllowedBudgetExcess == 1000m
        && afterReseed.OpeningTime == new TimeOnly(8, 0)
        && afterReseed.RestaurantName == "Test Restaurant";
    Console.WriteLine($"TEST_SEED_PRESERVES_ADMIN_CHANGES: {preserved}");

    if (roleCount != 2 || settingCount != 1 || !preserved)
    {
        Console.Error.WriteLine("Additional seeding validation failed!");
        return 1;
    }

    await sDb.Database.ExecuteSqlRawAsync("DELETE FROM [SystemSettings]; DELETE FROM [AspNetRoles];");
}

var results = new List<TestResult>();

async Task RunIsolatedAsync(string id, string scenario, string targetConstraint, Func<ApplicationDbContext, IServiceProvider, Task<string>> action)
{
    using var scope = provider.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var activeDb = db.Database.GetDbConnection().Database;
    if (!string.Equals(activeDb, "MasnadFood_Test", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"SAFETY ABORT: Expected MasnadFood_Test, got '{activeDb}'.");
    }

    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
        var detail = await action(db, scope.ServiceProvider);
        results.Add(new TestResult(id, scenario, targetConstraint, true, detail));
    }
    catch (Exception ex)
    {
        results.Add(new TestResult(id, scenario, targetConstraint, false, $"{ex.GetType().Name}: {ex.Message}"));
    }
    finally
    {
        await tx.RollbackAsync();
    }
}

// === GROUP A: UNIQUE INDEXES (DB-001 .. DB-006) ===
await RunIsolatedAsync("DB-001", "Reject duplicate BusinessDate", "UX_DailySessions_BusinessDate", async (db, _) =>
{
    var d = new DateOnly(2026, 12, 10);
    db.DailySessions.Add(new DailySession { BusinessDate = d, BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R" });
    await db.SaveChangesAsync();
    db.DailySessions.Add(new DailySession { BusinessDate = d, BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R" });
    try { await db.SaveChangesAsync(); throw new Exception("Duplicate BusinessDate succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 2601, 2627); }
});

await RunIsolatedAsync("DB-002", "Reject duplicate DailyParticipant for same session and user", "UX_DailyParticipants_DailySessionId_UserId", async (db, _) =>
{
    var g = await SeedGraphAsync(db);
    db.DailyParticipants.Add(new DailyParticipant { DailySessionId = g.session.Id, UserId = g.emp.Id, EmployeeFullNameSnapshot = g.emp.FullName });
    try { await db.SaveChangesAsync(); throw new Exception("Duplicate participant succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 2601, 2627); }
});

await RunIsolatedAsync("DB-003", "Reject second Order for same DailyParticipant", "UX_Orders_DailyParticipantId", async (db, _) =>
{
    var g = await SeedGraphAsync(db);
    db.Orders.Add(new Order { DailyParticipantId = g.empPart.Id });
    await db.SaveChangesAsync();

    db.ChangeTracker.Clear();
    db.Orders.Add(new Order { DailyParticipantId = g.empPart.Id });
    try { await db.SaveChangesAsync(); throw new Exception("Second order succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 2601, 2627); }
});

await RunIsolatedAsync("DB-004", "Reject duplicate FoodItem within same Order", "UX_OrderItems_OrderId_FoodItemId", async (db, _) =>
{
    var g = await SeedGraphAsync(db);
    var order = new Order { DailyParticipantId = g.empPart.Id };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    db.OrderItems.Add(new OrderItem { OrderId = order.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = g.item.Name, UnitSnapshot = g.item.Unit, UnitPriceSnapshot = g.item.Price, Quantity = 1 });
    await db.SaveChangesAsync();
    db.OrderItems.Add(new OrderItem { OrderId = order.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = g.item.Name, UnitSnapshot = g.item.Unit, UnitPriceSnapshot = g.item.Price, Quantity = 2 });
    try { await db.SaveChangesAsync(); throw new Exception("Duplicate OrderItem succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 2601, 2627); }
});

await RunIsolatedAsync("DB-005", "Reject duplicate OrderApproval for same OrderId and OrderRevision", "UX_OrderApprovals_OrderId_OrderRevision", async (db, _) =>
{
    var g = await SeedGraphAsync(db);
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.PendingApproval, SubmittedAtUtc = DateTime.UtcNow, OrderRevision = 1 };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    db.OrderApprovals.Add(new OrderApproval(order.Id, 1, g.admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow));
    await db.SaveChangesAsync();
    db.OrderApprovals.Add(new OrderApproval(order.Id, 1, g.admin.Id, ApprovalDecision.Rejected, 5400m, 400m, DateTime.UtcNow));
    try { await db.SaveChangesAsync(); throw new Exception("Duplicate OrderApproval succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 2601, 2627); }
});

await RunIsolatedAsync("DB-006", "Reject duplicate normalized username via Identity UserManager", "UserNameIndex", async (db, sp) =>
{
    var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
    var u1 = new ApplicationUser { UserName = "Ali.Ahmed", FullName = "Ali Ahmed", Gender = Gender.Male, PhoneNumber = "771111111" };
    var r1 = await userMgr.CreateAsync(u1, "Str0ngPass!23");
    if (!r1.Succeeded) throw new Exception(string.Join(";", r1.Errors.Select(e => e.Code)));

    var u2 = new ApplicationUser { UserName = "ali.ahmed", FullName = "Ali Duplicate", Gender = Gender.Male, PhoneNumber = "772222222" };
    var r2 = await userMgr.CreateAsync(u2, "Str0ngPass!23");
    if (r2.Succeeded) throw new Exception("Duplicate username succeeded!");
    return $"Identity rejected: {string.Join(",", r2.Errors.Select(e => e.Code))}";
});

// === GROUP B: FINANCIAL CONSTRAINTS (DB-007 .. DB-019) ===
await RunIsolatedAsync("DB-007", "Reject negative food prices", "CK_FoodItems_Price_Positive", async (db, _) =>
{
    var cat = new FoodCategory { Name = "Drinks" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();
    db.FoodItems.Add(new FoodItem { FoodCategoryId = cat.Id, Name = "Juice", Unit = "Cup", Price = -100m });
    try { await db.SaveChangesAsync(); throw new Exception("Negative price succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-008", "Reject zero food prices", "CK_FoodItems_Price_Positive", async (db, _) =>
{
    var cat = new FoodCategory { Name = "Drinks" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();
    db.FoodItems.Add(new FoodItem { FoodCategoryId = cat.Id, Name = "Water", Unit = "Bottle", Price = 0m });
    try { await db.SaveChangesAsync(); throw new Exception("Zero price succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-009", "Reject zero and negative quantities", "CK_OrderItems_Quantity_Positive", async (db, _) =>
{
    var g = await SeedGraphAsync(db);
    var order = new Order { DailyParticipantId = g.empPart.Id };
    db.Orders.Add(order);
    await db.SaveChangesAsync();

    string m0, mNeg;
    db.OrderItems.Add(new OrderItem { OrderId = order.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = g.item.Name, UnitSnapshot = g.item.Unit, UnitPriceSnapshot = g.item.Price, Quantity = 0 });
    try { await db.SaveChangesAsync(); throw new Exception("Zero quantity succeeded!"); }
    catch (DbUpdateException ex) { m0 = AssertSqlError(ex, 547); }

    db.ChangeTracker.Entries<OrderItem>().ToList().ForEach(e => e.State = EntityState.Detached);
    db.OrderItems.Add(new OrderItem { OrderId = order.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = g.item.Name, UnitSnapshot = g.item.Unit, UnitPriceSnapshot = g.item.Price, Quantity = -2 });
    try { await db.SaveChangesAsync(); throw new Exception("Negative quantity succeeded!"); }
    catch (DbUpdateException ex) { mNeg = AssertSqlError(ex, 547); }
    return $"0: {m0} | -2: {mNeg}";
});

await RunIsolatedAsync("DB-010", "Reject negative daily budgets", "CK_SystemSettings_DailyBudget_Positive", async (db, _) =>
{
    db.SystemSettings.Add(new SystemSetting { DailyBudget = -500m });
    try { await db.SaveChangesAsync(); throw new Exception("Negative budget succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-011", "Reject zero daily budgets via EF Core insertion", "CK_SystemSettings_DailyBudget_Positive", async (db, _) =>
{
    db.SystemSettings.Add(new SystemSetting { DailyBudget = 0m });
    try { await db.SaveChangesAsync(); throw new Exception("Zero budget succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-012", "Reject negative allowed budget excess", "CK_SystemSettings_AllowedBudgetExcess_NonNegative", async (db, _) =>
{
    db.SystemSettings.Add(new SystemSetting { AllowedBudgetExcess = -1m });
    try { await db.SaveChangesAsync(); throw new Exception("Negative excess succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-013", "Accept zero allowed budget excess", "CK_SystemSettings_AllowedBudgetExcess_NonNegative", async (db, _) =>
{
    var s = new SystemSetting { AllowedBudgetExcess = 0m };
    db.SystemSettings.Add(s);
    await db.SaveChangesAsync();
    return "Saved SystemSetting with AllowedBudgetExcess=0.00";
});

await RunIsolatedAsync("DB-014", "Accept NULL allowed budget excess in unconfigured SystemSettings", "CK_SystemSettings_AllowedBudgetExcess_NonNegative", async (db, _) =>
{
    var s = new SystemSetting { AllowedBudgetExcess = null, OpeningTime = null, RestaurantName = null };
    db.SystemSettings.Add(s);
    await db.SaveChangesAsync();
    return $"Saved unconfigured SystemSetting with AllowedBudgetExcess=NULL, IsConfigured={s.IsConfigured}";
});

await RunIsolatedAsync("DB-015", "Reject negative delivery fees", "CK_DailySessions_DeliveryFee_NonNegative", async (db, _) =>
{
    db.DailySessions.Add(new DailySession { BusinessDate = new DateOnly(2026, 12, 11), BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R", DeliveryFee = -10m });
    try { await db.SaveChangesAsync(); throw new Exception("Negative delivery fee succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-016", "Accept NULL delivery fees in incomplete session", "CK_DailySessions_DeliveryFee_NonNegative", async (db, _) =>
{
    var s = new DailySession { BusinessDate = new DateOnly(2026, 12, 12), Status = DailySessionStatus.Closed, BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R", DeliveryFee = null };
    db.DailySessions.Add(s);
    await db.SaveChangesAsync();
    return "Saved Closed session with DeliveryFee=NULL";
});

await RunIsolatedAsync("DB-017", "Accept zero delivery fees", "CK_DailySessions_DeliveryFee_NonNegative", async (db, _) =>
{
    var s = new DailySession { BusinessDate = new DateOnly(2026, 12, 13), Status = DailySessionStatus.Closed, BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R", DeliveryFee = 0m };
    db.DailySessions.Add(s);
    await db.SaveChangesAsync();
    return "Saved session with DeliveryFee=0.00";
});

await RunIsolatedAsync("DB-018", "Reject completed sessions without required delivery and completion metadata", "CK_DailySessions_CompletedRequiresDeliveryFee", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 14));
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = DateTime.UtcNow;
    g.session.ExportedByUserId = g.admin.Id;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = g.admin.Id;
    g.session.DeliveryFee = null;
    try { await db.SaveChangesAsync(); throw new Exception("Completed without DeliveryFee succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-019", "Accept correctly configured completed session", "CK_DailySessions_CompletedRequiresDeliveryFee", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 15));
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = DateTime.UtcNow;
    g.session.ExportedByUserId = g.admin.Id;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = g.admin.Id;
    g.session.DeliveryFee = 0m;
    await db.SaveChangesAsync();
    return "Saved Completed session with DeliveryFee=0.00 and full metadata";
});

// === GROUP C: TIME AND STATUS CONSTRAINTS (DB-020 .. DB-026) ===
await RunIsolatedAsync("DB-020", "Reject opening time after closing time", "CK_DailySessions_OpeningBeforeClosing", async (db, _) =>
{
    db.DailySessions.Add(new DailySession { BusinessDate = new DateOnly(2026, 12, 16), BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(11, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R" });
    try { await db.SaveChangesAsync(); throw new Exception("Opening > Closing succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-021", "Reject opening time equal to closing time", "CK_SystemSettings_OpeningBeforeClosing", async (db, _) =>
{
    db.SystemSettings.Add(new SystemSetting { OpeningTime = new TimeOnly(10, 50), ClosingTime = new TimeOnly(10, 50) });
    try { await db.SaveChangesAsync(); throw new Exception("Opening == Closing succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-022", "Reject invalid DailySessionStatus values", "CK_DailySessions_Status", async (db, _) =>
{
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [DailySessions] ([BusinessDate],[Status],[BasicBudget],[AllowedBudgetExcess],[OpeningTime],[ClosingTime],[RestaurantName]) " +
            "VALUES ('2026-12-17', 99, 5000, 500, '08:00:00', '10:50:00', N'R')");
        throw new Exception("Invalid DailySessionStatus succeeded!");
    }
    catch (SqlException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-023", "Reject invalid OrderStatus values", "CK_Orders_Status", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 18));
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [Orders] ([DailyParticipantId],[Status],[OrderRevision]) VALUES ({0}, 99, 1)", g.empPart.Id);
        throw new Exception("Invalid OrderStatus succeeded!");
    }
    catch (SqlException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-024", "Reject OrderRevision below 1 via EF Core insertion", "CK_Orders_OrderRevision_Positive", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 19));
    db.Orders.Add(new Order { DailyParticipantId = g.empPart.Id, OrderRevision = 0 });
    try { await db.SaveChangesAsync(); throw new Exception("OrderRevision 0 succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-025", "Reject invalid ApprovalDecision values", "CK_OrderApprovals_Decision", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 20));
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.PendingApproval, SubmittedAtUtc = DateTime.UtcNow };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderApprovals] ([OrderId],[OrderRevision],[ReviewedByUserId],[Decision],[OrderTotalSnapshot],[ExcessAmountSnapshot]) " +
            "VALUES ({0}, 1, {1}, 99, 5400, 400)", order.Id, g.admin.Id);
        throw new Exception("Invalid ApprovalDecision succeeded!");
    }
    catch (SqlException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-026", "Reject inconsistent order status timestamps", "CK_Orders_StatusTimestamps", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 21));
    db.Orders.Add(new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = null });
    try { await db.SaveChangesAsync(); throw new Exception("Confirmed with null SubmittedAtUtc succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

// === GROUP D: HISTORICAL DATA INTEGRITY (DB-027 .. DB-032) ===
await RunIsolatedAsync("DB-027", "Changing FoodItem.Price must not change OrderItem.UnitPriceSnapshot", "Historical snapshot isolation", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 22));
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = DateTime.UtcNow };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    var oi = new OrderItem { OrderId = order.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = g.item.Name, UnitSnapshot = g.item.Unit, UnitPriceSnapshot = g.item.Price, Quantity = 1 };
    db.OrderItems.Add(oi);
    await db.SaveChangesAsync();

    g.item.Price = 3200m;
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.OrderItems.AsNoTracking().SingleAsync(x => x.Id == oi.Id);
    if (reloaded.UnitPriceSnapshot != 2500m) throw new Exception($"Snapshot changed to {reloaded.UnitPriceSnapshot}");
    return "FoodItem.Price=3200.00, OrderItem.UnitPriceSnapshot preserved at 2500.00";
});

await RunIsolatedAsync("DB-028", "Changing SystemSetting.DailyBudget must not change DailySession.BasicBudget", "Snapshot independence (no FK)", async (db, _) =>
{
    var setting = new SystemSetting { DailyBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), RestaurantName = "R" };
    db.SystemSettings.Add(setting);
    var session = new DailySession { BusinessDate = new DateOnly(2026, 12, 23), BasicBudget = setting.DailyBudget, AllowedBudgetExcess = setting.AllowedBudgetExcess!.Value, OpeningTime = setting.OpeningTime!.Value, ClosingTime = setting.ClosingTime, RestaurantName = setting.RestaurantName! };
    db.DailySessions.Add(session);
    await db.SaveChangesAsync();

    setting.DailyBudget = 7500m;
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == session.Id);
    if (reloaded.BasicBudget != 5000m) throw new Exception($"BasicBudget changed to {reloaded.BasicBudget}");
    return "SystemSetting.DailyBudget=7500.00, DailySession.BasicBudget preserved at 5000.00";
});

await RunIsolatedAsync("DB-029", "Changing current allowed excess must not change historical DailySession value", "Snapshot independence (no FK)", async (db, _) =>
{
    var setting = new SystemSetting { DailyBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), RestaurantName = "R" };
    db.SystemSettings.Add(setting);
    var session = new DailySession { BusinessDate = new DateOnly(2026, 12, 24), BasicBudget = setting.DailyBudget, AllowedBudgetExcess = setting.AllowedBudgetExcess!.Value, OpeningTime = setting.OpeningTime!.Value, ClosingTime = setting.ClosingTime, RestaurantName = setting.RestaurantName! };
    db.DailySessions.Add(session);
    await db.SaveChangesAsync();

    setting.AllowedBudgetExcess = 1500m;
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == session.Id);
    if (reloaded.AllowedBudgetExcess != 500m) throw new Exception($"AllowedBudgetExcess changed to {reloaded.AllowedBudgetExcess}");
    return "SystemSetting.AllowedBudgetExcess=1500.00, DailySession.AllowedBudgetExcess preserved at 500.00";
});

await RunIsolatedAsync("DB-030", "Archiving historical food item preserves existing OrderItem references", "IsArchived + Restrict FK", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 25));
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = DateTime.UtcNow };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    var oi = new OrderItem { OrderId = order.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = g.item.Name, UnitSnapshot = g.item.Unit, UnitPriceSnapshot = g.item.Price, Quantity = 1 };
    db.OrderItems.Add(oi);
    await db.SaveChangesAsync();

    g.item.IsArchived = true;
    g.item.IsAvailable = false;
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.OrderItems.Include(x => x.FoodItem).AsNoTracking().SingleAsync(x => x.Id == oi.Id);
    if (!reloaded.FoodItem.IsArchived || reloaded.FoodItem.IsAvailable) throw new Exception("Archive state mismatch");
    return "Archived item kept OrderItem FK and snapshot intact";
});

await RunIsolatedAsync("DB-031", "Deactivating employee preserves DailyParticipant and Order records", "IsActive=false + Restrict FK", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 26));
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.Confirmed, SubmittedAtUtc = DateTime.UtcNow };
    db.Orders.Add(order);
    await db.SaveChangesAsync();

    g.emp.IsActive = false;
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.Orders.Include(o => o.DailyParticipant).ThenInclude(p => p.User).AsNoTracking().SingleAsync(o => o.Id == order.Id);
    if (reloaded.DailyParticipant.User.IsActive) throw new Exception("User still active");
    return "Disabled user preserved DailyParticipant and Order";
});

await RunIsolatedAsync("DB-032", "Previous approval decisions remain associated with original revision", "OrderApproval append-only + OrderRevision", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 27));
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.PendingApproval, SubmittedAtUtc = DateTime.UtcNow, OrderRevision = 1 };
    db.Orders.Add(order);
    await db.SaveChangesAsync();

    db.OrderApprovals.Add(new OrderApproval(order.Id, 1, g.admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow));
    order.Status = OrderStatus.Confirmed;
    await db.SaveChangesAsync();

    order.OrderRevision = 2;
    order.Status = OrderStatus.PendingApproval;
    await db.SaveChangesAsync();
    db.OrderApprovals.Add(new OrderApproval(order.Id, 2, g.admin.Id, ApprovalDecision.Rejected, 5500m, 500m, DateTime.UtcNow, "Too high"));
    order.Status = OrderStatus.Rejected;
    await db.SaveChangesAsync();

    db.ChangeTracker.Clear();
    var approvals = await db.OrderApprovals.AsNoTracking().Where(a => a.OrderId == order.Id).OrderBy(a => a.OrderRevision).ToListAsync();
    if (approvals.Count != 2 || approvals[0].OrderRevision != 1 || approvals[0].Decision != ApprovalDecision.Approved || approvals[1].OrderRevision != 2 || approvals[1].Decision != ApprovalDecision.Rejected)
        throw new Exception("Approval revision history corrupted");
    return "Rev 1 Approved & Rev 2 Rejected both preserved untouched";
});

// === GROUP E: AUDIT AND REFERENTIAL INTEGRITY (DB-033 .. DB-043) ===
await RunIsolatedAsync("DB-033", "Reject User audit events without ActorUserId", "CK_AuditLogs_ActorConsistency", async (db, _) =>
{
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [AuditLogs] ([ActorUserId],[ActorType],[Action],[EntityType],[EntityId]) VALUES (NULL, 1, N'Update', N'Order', N'1')");
        throw new Exception("User audit without ActorUserId succeeded!");
    }
    catch (SqlException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-034", "Reject System audit events with ActorUserId", "CK_AuditLogs_ActorConsistency", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 28));
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [AuditLogs] ([ActorUserId],[ActorType],[Action],[EntityType],[EntityId]) VALUES ({0}, 2, N'AutoClose', N'DailySession', N'1')", g.admin.Id);
        throw new Exception("System audit with ActorUserId succeeded!");
    }
    catch (SqlException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-035", "Accept valid system audit events without ActorUserId", "CK_AuditLogs_ActorConsistency", async (db, _) =>
{
    var log = AuditLog.ForSystem("AutoClose", "DailySession", "1", DateTime.UtcNow, "{\"Status\":2}", "{\"Status\":3}");
    db.AuditLogs.Add(log);
    await db.SaveChangesAsync();
    return $"Saved System AuditLog Id={log.Id}";
});

await RunIsolatedAsync("DB-036", "Reject malformed audit JSON", "CK_AuditLogs_NewValuesJson_Valid", async (db, _) =>
{
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [AuditLogs] ([ActorUserId],[ActorType],[Action],[EntityType],[EntityId],[NewValuesJson]) VALUES (NULL, 2, N'AutoClose', N'DailySession', N'1', {0})",
            "{bad json");
        throw new Exception("Malformed JSON succeeded!");
    }
    catch (SqlException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-037", "Reject invalid foreign key references", "FK_OrderItems_FoodItems_FoodItemId", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 29));
    var order = new Order { DailyParticipantId = g.empPart.Id };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    db.OrderItems.Add(new OrderItem { OrderId = order.Id, FoodItemId = 999999, FoodItemNameSnapshot = "Fake", UnitSnapshot = "Plate", UnitPriceSnapshot = 1000m, Quantity = 1 });
    try { await db.SaveChangesAsync(); throw new Exception("Invalid FK succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-038", "Prevent deletion of parent entity with historical references", "Restrict / NO ACTION FK", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 30));
    var order = new Order { DailyParticipantId = g.empPart.Id };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    db.OrderItems.Add(new OrderItem { OrderId = order.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = g.item.Name, UnitSnapshot = g.item.Unit, UnitPriceSnapshot = g.item.Price, Quantity = 1 });
    await db.SaveChangesAsync();

    var itemId = g.item.Id;
    db.ChangeTracker.Clear();
    var itemRef = await db.FoodItems.SingleAsync(x => x.Id == itemId);
    db.FoodItems.Remove(itemRef);
    try { await db.SaveChangesAsync(); throw new Exception("Deleting referenced FoodItem succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-039", "Reject OrderApproval modification through SaveChanges & SaveChangesAsync", "AppendOnlySaveChangesInterceptor", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2026, 12, 31));
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.PendingApproval, SubmittedAtUtc = DateTime.UtcNow };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    var approval = new OrderApproval(order.Id, 1, g.admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow);
    db.OrderApprovals.Add(approval);
    await db.SaveChangesAsync();

    db.Entry(approval).State = EntityState.Modified;
    try { db.SaveChanges(); throw new Exception("Sync modify succeeded!"); }
    catch (InvalidOperationException) { }
    try { await db.SaveChangesAsync(); throw new Exception("Async modify succeeded!"); }
    catch (InvalidOperationException ex) { return $"Sync & Async blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-040", "Reject OrderApproval deletion through SaveChanges & SaveChangesAsync", "AppendOnlySaveChangesInterceptor", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 1, 1));
    var order = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.PendingApproval, SubmittedAtUtc = DateTime.UtcNow };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    var approval = new OrderApproval(order.Id, 1, g.admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow);
    db.OrderApprovals.Add(approval);
    await db.SaveChangesAsync();

    db.OrderApprovals.Remove(approval);
    try { db.SaveChanges(); throw new Exception("Sync delete succeeded!"); }
    catch (InvalidOperationException) { }
    try { await db.SaveChangesAsync(); throw new Exception("Async delete succeeded!"); }
    catch (InvalidOperationException ex) { return $"Sync & Async blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-041", "Reject AuditLog modification through SaveChanges & SaveChangesAsync", "AppendOnlySaveChangesInterceptor", async (db, _) =>
{
    var log = AuditLog.ForSystem("AutoOpen", "DailySession", "1", DateTime.UtcNow);
    db.AuditLogs.Add(log);
    await db.SaveChangesAsync();

    db.Entry(log).State = EntityState.Modified;
    try { db.SaveChanges(); throw new Exception("Sync modify succeeded!"); }
    catch (InvalidOperationException) { }
    try { await db.SaveChangesAsync(); throw new Exception("Async modify succeeded!"); }
    catch (InvalidOperationException ex) { return $"Sync & Async blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-042", "Reject AuditLog deletion through SaveChanges & SaveChangesAsync", "AppendOnlySaveChangesInterceptor", async (db, _) =>
{
    var log = AuditLog.ForSystem("AutoOpen", "DailySession", "1", DateTime.UtcNow);
    db.AuditLogs.Add(log);
    await db.SaveChangesAsync();

    db.AuditLogs.Remove(log);
    try { db.SaveChanges(); throw new Exception("Sync delete succeeded!"); }
    catch (InvalidOperationException) { }
    try { await db.SaveChangesAsync(); throw new Exception("Async delete succeeded!"); }
    catch (InvalidOperationException ex) { return $"Sync & Async blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-043", "Verify physical ApplicationUser deletion protection", "AppendOnlySaveChangesInterceptor", async (db, _) =>
{
    var u = new ApplicationUser { Id = Guid.NewGuid(), UserName = "deltest", NormalizedUserName = "DELTEST", FullName = "Delete Test", Gender = Gender.Male, PhoneNumber = "770000999", SecurityStamp = Guid.NewGuid().ToString() };
    db.Users.Add(u);
    await db.SaveChangesAsync();

    db.Users.Remove(u);
    try { db.SaveChanges(); throw new Exception("Sync user delete succeeded!"); }
    catch (InvalidOperationException) { }
    try { await db.SaveChangesAsync(); throw new Exception("Async user delete succeeded!"); }
    catch (InvalidOperationException ex) { return $"Sync & Async blocked: {ex.Message}"; }
});

// === GROUP F: CONCURRENCY AND TIMESTAMPS (DB-044 .. DB-050) ===
await RunIsolatedAsync("DB-044", "Verify RowVersion is generated on insertion", "rowversion store-generated", async (db, _) =>
{
    var cat = new FoodCategory { Name = "Snacks" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();
    var item = new FoodItem { FoodCategoryId = cat.Id, Name = "Sambosa", Unit = "Piece", Price = 200m };
    db.FoodItems.Add(item);
    await db.SaveChangesAsync();
    if (item.RowVersion.Length != 8 || item.RowVersion.All(b => b == 0))
        throw new Exception("RowVersion not generated!");
    return $"RowVersion generated (8 bytes: {Convert.ToHexString(item.RowVersion)})";
});

await RunIsolatedAsync("DB-045", "Verify RowVersion changes after updating entity", "rowversion OnAddOrUpdate", async (db, _) =>
{
    var cat = new FoodCategory { Name = "Snacks" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();
    var item = new FoodItem { FoodCategoryId = cat.Id, Name = "Falafel", Unit = "Plate", Price = 500m };
    db.FoodItems.Add(item);
    await db.SaveChangesAsync();
    var v1 = item.RowVersion.ToArray();

    item.Price = 600m;
    await db.SaveChangesAsync();
    if (v1.SequenceEqual(item.RowVersion))
        throw new Exception("RowVersion did not change on update!");
    return $"RowVersion changed: {Convert.ToHexString(v1)} -> {Convert.ToHexString(item.RowVersion)}";
});

// DB-046: Two separate DbContext instances on MasnadFood_Test with cleanup
{
    string? db046Detail = null;
    var db046Pass = false;
    int? createdCatId = null;
    int? createdItemId = null;
    try
    {
        using var s1 = provider.CreateScope();
        using var s2 = provider.CreateScope();
        var db1 = s1.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var db2 = s2.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var cat = new FoodCategory { Name = "ConcurrencyTestCat" };
        db1.FoodCategories.Add(cat);
        await db1.SaveChangesAsync();
        createdCatId = cat.Id;

        var item = new FoodItem { FoodCategoryId = cat.Id, Name = "ConcurrencyTestItem", Unit = "Unit", Price = 1000m };
        db1.FoodItems.Add(item);
        await db1.SaveChangesAsync();
        createdItemId = item.Id;

        var itemFrom1 = await db1.FoodItems.SingleAsync(x => x.Id == item.Id);
        var itemFrom2 = await db2.FoodItems.SingleAsync(x => x.Id == item.Id);

        itemFrom1.Price = 1100m;
        await db1.SaveChangesAsync();

        itemFrom2.Price = 1200m;
        try
        {
            await db2.SaveChangesAsync();
            throw new Exception("Second concurrent save succeeded unexpectedly!");
        }
        catch (DbUpdateConcurrencyException ex)
        {
            db046Pass = true;
            db046Detail = $"DbUpdateConcurrencyException raised as expected: {ex.Message}";
        }
    }
    catch (Exception ex)
    {
        db046Pass = false;
        db046Detail = $"{ex.GetType().Name}: {ex.Message}";
    }
    finally
    {
        using var cleanScope = provider.CreateScope();
        var cleanDb = cleanScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (createdItemId.HasValue)
            await cleanDb.Database.ExecuteSqlRawAsync("DELETE FROM [FoodItems] WHERE [Id] = {0}", createdItemId.Value);
        if (createdCatId.HasValue)
            await cleanDb.Database.ExecuteSqlRawAsync("DELETE FROM [FoodCategories] WHERE [Id] = {0}", createdCatId.Value);
    }
    results.Add(new TestResult("DB-046", "Verify conflicting updates from two DbContext instances raise concurrency exception", "FoodItem.RowVersion", db046Pass, db046Detail!));
}

await RunIsolatedAsync("DB-047", "Verify CreatedAtUtc is populated", "UtcTimestampSaveChangesInterceptor", async (db, _) =>
{
    var t0 = new DateTimeOffset(2026, 12, 5, 8, 15, 0, TimeSpan.Zero);
    fakeTime.SetUtcNow(t0);
    var cat = new FoodCategory { Name = "Breakfast" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();
    if (cat.CreatedAtUtc != t0.UtcDateTime) throw new Exception($"Expected {t0.UtcDateTime}, got {cat.CreatedAtUtc}");
    return $"CreatedAtUtc={cat.CreatedAtUtc:O}";
});

await RunIsolatedAsync("DB-048", "Verify UpdatedAtUtc changes on modification", "UtcTimestampSaveChangesInterceptor", async (db, _) =>
{
    var t0 = new DateTimeOffset(2026, 12, 5, 8, 15, 0, TimeSpan.Zero);
    var t1 = new DateTimeOffset(2026, 12, 5, 9, 30, 0, TimeSpan.Zero);
    fakeTime.SetUtcNow(t0);
    var cat = new FoodCategory { Name = "Soups" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();

    fakeTime.SetUtcNow(t1);
    cat.Name = "Hot Soups";
    await db.SaveChangesAsync();
    if (cat.UpdatedAtUtc != t1.UtcDateTime) throw new Exception($"Expected {t1.UtcDateTime}, got {cat.UpdatedAtUtc}");
    return $"UpdatedAtUtc={t0.UtcDateTime:O} -> {cat.UpdatedAtUtc:O}";
});

await RunIsolatedAsync("DB-049", "Verify CreatedAtUtc remains unchanged on modification", "UtcTimestampSaveChangesInterceptor", async (db, _) =>
{
    var t0 = new DateTimeOffset(2026, 12, 5, 8, 15, 0, TimeSpan.Zero);
    var t1 = new DateTimeOffset(2026, 12, 5, 9, 45, 0, TimeSpan.Zero);
    fakeTime.SetUtcNow(t0);
    var cat = new FoodCategory { Name = "Salads" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();

    fakeTime.SetUtcNow(t1);
    cat.CreatedAtUtc = t1.UtcDateTime.AddDays(5);
    cat.Name = "Fresh Salads";
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.FoodCategories.AsNoTracking().SingleAsync(c => c.Id == cat.Id);
    if (reloaded.CreatedAtUtc != t0.UtcDateTime) throw new Exception($"CreatedAtUtc modified to {reloaded.CreatedAtUtc}");
    return $"CreatedAtUtc preserved at {reloaded.CreatedAtUtc:O}, UpdatedAtUtc={reloaded.UpdatedAtUtc:O}";
});

await RunIsolatedAsync("DB-050", "Verify SystemSetting.UpdatedAtUtc is handled correctly", "UtcTimestampSaveChangesInterceptor", async (db, _) =>
{
    var t0 = new DateTimeOffset(2026, 12, 5, 6, 0, 0, TimeSpan.Zero);
    var t1 = new DateTimeOffset(2026, 12, 5, 6, 30, 0, TimeSpan.Zero);
    fakeTime.SetUtcNow(t0);
    var s = new SystemSetting();
    db.SystemSettings.Add(s);
    await db.SaveChangesAsync();
    if (s.UpdatedAtUtc != t0.UtcDateTime) throw new Exception($"Insert UpdatedAtUtc mismatch: {s.UpdatedAtUtc}");

    fakeTime.SetUtcNow(t1);
    s.DailyBudget = 5500m;
    await db.SaveChangesAsync();
    if (s.UpdatedAtUtc != t1.UtcDateTime) throw new Exception($"Modify UpdatedAtUtc mismatch: {s.UpdatedAtUtc}");
    return $"SystemSetting.UpdatedAtUtc={t0.UtcDateTime:O} -> {s.UpdatedAtUtc:O}";
});

// === GROUP G: STEP 08.3 SENTINEL / HARDENING REGRESSION TESTS (DB-051 .. DB-060) ===
await RunIsolatedAsync("DB-051", "EF Core insertion with DailyBudget = 0 must be rejected", "CK_SystemSettings_DailyBudget_Positive + ValueGeneratedNever", async (db, _) =>
{
    db.SystemSettings.Add(new SystemSetting { DailyBudget = 0m });
    try { await db.SaveChangesAsync(); throw new Exception("EF Core Add with DailyBudget = 0 succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-052", "EF Core insertion with DailyBudget = -1 must be rejected", "CK_SystemSettings_DailyBudget_Positive + ValueGeneratedNever", async (db, _) =>
{
    db.SystemSettings.Add(new SystemSetting { DailyBudget = -1m });
    try { await db.SaveChangesAsync(); throw new Exception("EF Core Add with DailyBudget = -1 succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-053", "EF Core insertion with default DailyBudget must preserve 5000", "SystemDefaults.DefaultDailyBudget + ValueGeneratedNever", async (db, _) =>
{
    var s = new SystemSetting();
    db.SystemSettings.Add(s);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.SystemSettings.AsNoTracking().SingleAsync(x => x.Id == SystemDefaults.SystemSettingId);
    if (reloaded.DailyBudget != 5000m) throw new Exception($"Expected 5000.00, got {reloaded.DailyBudget}");
    return $"Default DailyBudget persisted as {reloaded.DailyBudget:0.00}";
});

await RunIsolatedAsync("DB-054", "EF Core insertion with OrderRevision = 0 must be rejected", "CK_Orders_OrderRevision_Positive + ValueGeneratedNever", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 1, 2));
    db.Orders.Add(new Order { DailyParticipantId = g.empPart.Id, OrderRevision = 0 });
    try { await db.SaveChangesAsync(); throw new Exception("EF Core Add with OrderRevision = 0 succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-055", "EF Core insertion with OrderRevision = -1 must be rejected", "CK_Orders_OrderRevision_Positive + ValueGeneratedNever", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 1, 3));
    db.Orders.Add(new Order { DailyParticipantId = g.empPart.Id, OrderRevision = -1 });
    try { await db.SaveChangesAsync(); throw new Exception("EF Core Add with OrderRevision = -1 succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-056", "EF Core insertion with default OrderRevision must preserve 1", "Order.OrderRevision default + ValueGeneratedNever", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 1, 4));
    var order = new Order { DailyParticipantId = g.empPart.Id };
    db.Orders.Add(order);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == order.Id);
    if (reloaded.OrderRevision != 1) throw new Exception($"Expected OrderRevision 1, got {reloaded.OrderRevision}");
    return $"Default OrderRevision persisted as {reloaded.OrderRevision}";
});

await RunIsolatedAsync("DB-057", "Explicit valid boolean values must not be replaced by opposite defaults", "ValueGeneratedNever on bool properties", async (db, _) =>
{
    var u = new ApplicationUser
    {
        Id = Guid.NewGuid(),
        UserName = "boolcheck",
        NormalizedUserName = "BOOLCHECK",
        FullName = "Bool Check",
        Gender = Gender.Male,
        PhoneNumber = "770000123",
        SecurityStamp = Guid.NewGuid().ToString(),
        IsActive = false,
        MustChangePassword = false
    };
    var cat = new FoodCategory { Name = "InactiveCat", IsActive = false };
    db.Users.Add(u);
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();

    var item = new FoodItem { FoodCategoryId = cat.Id, Name = "UnavailableArchived", Unit = "Plate", Price = 1000m, IsAvailable = false, IsArchived = true };
    db.FoodItems.Add(item);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var ru = await db.Users.AsNoTracking().SingleAsync(x => x.Id == u.Id);
    var rc = await db.FoodCategories.AsNoTracking().SingleAsync(x => x.Id == cat.Id);
    var ri = await db.FoodItems.AsNoTracking().SingleAsync(x => x.Id == item.Id);
    if (ru.IsActive || ru.MustChangePassword || rc.IsActive || ri.IsAvailable || !ri.IsArchived)
        throw new Exception("Explicit bool values were overwritten by DB defaults!");
    return "User(IsActive=false, MustChangePassword=false), Category(IsActive=false), FoodItem(IsAvailable=false, IsArchived=true) preserved";
});

await RunIsolatedAsync("DB-058", "Invalid enum values must not silently become valid default values", "CK_*_Status + ValueGeneratedNever on enum properties", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 1, 5));

    db.DailySessions.Add(new DailySession
    {
        BusinessDate = new DateOnly(2027, 1, 6),
        Status = (DailySessionStatus)0,
        BasicBudget = 5000m,
        AllowedBudgetExcess = 500m,
        OpeningTime = new TimeOnly(8, 0),
        ClosingTime = new TimeOnly(10, 50),
        RestaurantName = "R"
    });
    string sErr;
    try { await db.SaveChangesAsync(); throw new Exception("Invalid DailySessionStatus 0 silently became Scheduled!"); }
    catch (DbUpdateException ex) { sErr = AssertSqlError(ex, 547); }

    db.ChangeTracker.Entries<DailySession>().Where(e => e.State == EntityState.Added).ToList().ForEach(e => e.State = EntityState.Detached);
    db.Orders.Add(new Order { DailyParticipantId = g.empPart.Id, Status = (OrderStatus)0 });
    string oErr;
    try { await db.SaveChangesAsync(); throw new Exception("Invalid OrderStatus 0 silently became Draft!"); }
    catch (DbUpdateException ex) { oErr = AssertSqlError(ex, 547); }

    return $"Session(0): {sErr} | Order(0): {oErr}";
});

await RunIsolatedAsync("DB-059", "AllowedBudgetExcess = 0 must remain zero", "CK_*_AllowedBudgetExcess_NonNegative", async (db, _) =>
{
    var setting = new SystemSetting { AllowedBudgetExcess = 0m };
    var session = new DailySession { BusinessDate = new DateOnly(2027, 1, 7), BasicBudget = 5000m, AllowedBudgetExcess = 0m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R" };
    db.SystemSettings.Add(setting);
    db.DailySessions.Add(session);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var rSet = await db.SystemSettings.AsNoTracking().SingleAsync(x => x.Id == SystemDefaults.SystemSettingId);
    var rSes = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == session.Id);
    if (rSet.AllowedBudgetExcess != 0m || rSes.AllowedBudgetExcess != 0m)
        throw new Exception("AllowedBudgetExcess 0.00 was not preserved!");
    return "SystemSetting.AllowedBudgetExcess=0.00 and DailySession.AllowedBudgetExcess=0.00 preserved";
});

await RunIsolatedAsync("DB-060", "DeliveryFee = 0 and DeliveryFee = NULL must remain distinguishable", "DailySession.DeliveryFee nullable decimal(18,2)", async (db, _) =>
{
    var sNull = new DailySession { BusinessDate = new DateOnly(2027, 1, 8), Status = DailySessionStatus.Closed, BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R", DeliveryFee = null };
    var sZero = new DailySession { BusinessDate = new DateOnly(2027, 1, 9), Status = DailySessionStatus.Closed, BasicBudget = 5000m, AllowedBudgetExcess = 500m, OpeningTime = new TimeOnly(8, 0), ClosingTime = new TimeOnly(10, 50), RestaurantName = "R", DeliveryFee = 0m };
    db.DailySessions.AddRange(sNull, sZero);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var rNull = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == sNull.Id);
    var rZero = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == sZero.Id);
    if (rNull.DeliveryFee is not null || rZero.DeliveryFee != 0m)
        throw new Exception($"Expected null vs 0.00, got {rNull.DeliveryFee} vs {rZero.DeliveryFee}");
    return "sNull.DeliveryFee is NULL, sZero.DeliveryFee == 0.00";
});

Console.WriteLine("=== 60 INTEGRATION TEST RESULTS ===");
foreach (var r in results)
{
    Console.WriteLine($"{r.Id} | {(r.Passed ? "PASS" : "FAIL")} | {r.Constraint} | {r.Scenario} | {r.Detail}");
}

var passed = results.Count(r => r.Passed);
var failed = results.Count(r => !r.Passed);
Console.WriteLine($"SUMMARY: Planned=60, Executed={results.Count}, Passed={passed}, Failed={failed}");

return failed == 0 ? 0 : 1;

static ServiceProvider BuildServices(string connectionString, TimeProvider customTimeProvider)
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton(customTimeProvider);
    services.AddPersistence(connectionString);
    services
        .AddIdentityCore<ApplicationUser>(options => options.User.RequireUniqueEmail = false)
        .AddRoles<ApplicationRole>()
        .AddEntityFrameworkStores<ApplicationDbContext>();
    return services.BuildServiceProvider();
}

static SqlException? FindSqlException(Exception ex)
{
    var cur = ex;
    while (cur is not null)
    {
        if (cur is SqlException sqlEx) return sqlEx;
        cur = cur.InnerException;
    }
    return null;
}

static string AssertSqlError(Exception ex, params int[] expectedNumbers)
{
    var sql = FindSqlException(ex)
        ?? throw new InvalidOperationException($"Expected SqlException, got {ex.GetType().Name}: {ex.Message}");
    if (!expectedNumbers.Contains(sql.Number))
    {
        throw new InvalidOperationException($"Expected SQL Error [{string.Join(",", expectedNumbers)}], got {sql.Number}: {sql.Message}");
    }
    return $"SqlException #{sql.Number}: {sql.Message.Split('\n')[0].Trim()}";
}

static async Task<(ApplicationUser emp, ApplicationUser admin, FoodCategory cat, FoodItem item, DailySession session, DailyParticipant empPart, DailyParticipant adminPart)>
    SeedGraphAsync(ApplicationDbContext db, DateOnly? date = null)
{
    var emp = new ApplicationUser
    {
        Id = Guid.NewGuid(),
        UserName = $"emp_{Guid.NewGuid():N}"[..16],
        NormalizedUserName = $"EMP_{Guid.NewGuid():N}"[..16],
        FullName = "Test Employee",
        Gender = Gender.Male,
        PhoneNumber = "777000111",
        SecurityStamp = Guid.NewGuid().ToString()
    };
    var admin = new ApplicationUser
    {
        Id = Guid.NewGuid(),
        UserName = $"adm_{Guid.NewGuid():N}"[..16],
        NormalizedUserName = $"ADM_{Guid.NewGuid():N}"[..16],
        FullName = "Test Admin",
        Gender = Gender.Female,
        PhoneNumber = "777000222",
        SecurityStamp = Guid.NewGuid().ToString()
    };
    db.Users.AddRange(emp, admin);

    var cat = new FoodCategory { Name = "Main Dishes" };
    db.FoodCategories.Add(cat);
    await db.SaveChangesAsync();

    var item = new FoodItem { FoodCategoryId = cat.Id, Name = "Mandi Chicken", Unit = "Plate", Price = 2500m };
    db.FoodItems.Add(item);

    var session = new DailySession
    {
        BusinessDate = date ?? new DateOnly(2026, 12, 5),
        Status = DailySessionStatus.Open,
        BasicBudget = 5000m,
        AllowedBudgetExcess = 500m,
        OpeningTime = new TimeOnly(7, 30),
        ClosingTime = new TimeOnly(10, 50),
        RestaurantName = "Al-Saeed Restaurant",
        OpenedAtUtc = DateTime.UtcNow
    };
    db.DailySessions.Add(session);
    await db.SaveChangesAsync();

    var empPart = new DailyParticipant { DailySessionId = session.Id, UserId = emp.Id, EmployeeFullNameSnapshot = emp.FullName };
    var adminPart = new DailyParticipant { DailySessionId = session.Id, UserId = admin.Id, EmployeeFullNameSnapshot = admin.FullName };
    db.DailyParticipants.AddRange(empPart, adminPart);
    await db.SaveChangesAsync();

    return (emp, admin, cat, item, session, empPart, adminPart);
}

sealed record TestResult(string Id, string Scenario, string Constraint, bool Passed, string Detail);

sealed class MutableFakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public MutableFakeTimeProvider(DateTimeOffset initialUtcNow) => _utcNow = initialUtcNow;

    public void SetUtcNow(DateTimeOffset value) => _utcNow = value;

    public override DateTimeOffset GetUtcNow() => _utcNow;
}

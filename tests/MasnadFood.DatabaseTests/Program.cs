using System.Diagnostics;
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

// Additional Seeding Validation (idempotency, menu integrity, CLI preflight/apply, & preserving admin/pre-existing data)
Console.WriteLine("=== ADDITIONAL SEEDING VALIDATION (MasnadFood_Test) ===");
{
    using var sScope = provider.CreateScope();
    var sDb = sScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var seeder = sScope.ServiceProvider.GetRequiredService<DatabaseSeeder>();

    await sDb.Database.ExecuteSqlRawAsync(
        "DELETE FROM [FoodItems]; DELETE FROM [FoodCategories]; DELETE FROM [SystemSettings]; DELETE FROM [AspNetRoles];");

    var repoRoot = FindRepoRoot();
    var initDll = Path.Combine(
        repoRoot,
        "tools",
        "MosnadFood.DatabaseInitialization",
        "bin",
        "Debug",
        "net10.0",
        "MosnadFood.DatabaseInitialization.dll");
    if (!File.Exists(initDll))
    {
        Console.Error.WriteLine($"DatabaseInitialization binary not found at '{initDll}'. Build the tool first.");
        return 1;
    }

    // 1) Read-only preflight without --apply must keep 0 rows
    var preflight = await RunInitToolAsync(initDll, Path.GetTempPath(), testConnectionString, "--confirm-database", "MasnadFood_Test");
    if (preflight.ExitCode != 0
        || !preflight.StdOut.Contains("Read-only preflight complete", StringComparison.Ordinal)
        || await sDb.FoodCategories.CountAsync() != 0
        || await sDb.FoodItems.CountAsync() != 0)
    {
        Console.Error.WriteLine($"Preflight check failed (exit={preflight.ExitCode}): {preflight.StdOut} {preflight.StdErr}");
        return 1;
    }
    Console.WriteLine("TEST_INIT_PREFLIGHT_READONLY: PASS");

    // 2) First --apply seeds 2 roles, 1 setting, 22 categories, and 207 menu items
    var apply1 = await RunInitToolAsync(initDll, Path.GetTempPath(), testConnectionString, "--confirm-database", "MasnadFood_Test", "--apply");
    if (apply1.ExitCode != 0)
    {
        Console.Error.WriteLine($"First --apply failed (exit={apply1.ExitCode}): {apply1.StdOut} {apply1.StdErr}");
        return 1;
    }

    var roleCount = await sDb.Roles.CountAsync();
    var settingCount = await sDb.SystemSettings.CountAsync();
    var catCount1 = await sDb.FoodCategories.CountAsync();
    var itemCount1 = await sDb.FoodItems.CountAsync();

    var allSeededItems = await sDb.FoodItems.Include(i => i.Category).AsNoTracking().ToListAsync();
    var allUnitsValid = allSeededItems.All(i => i.Unit == "طلب" && i.Price > 0m && i.IsAvailable && !i.IsArchived && i.FoodCategoryId == i.Category.Id);
    var pastryChicken = allSeededItems.Where(i => i.Category.Name == "فطائر" && i.Name == "فطيرة دجاج").ToList();
    var pastryVeg = allSeededItems.Where(i => i.Category.Name == "فطائر" && i.Name == "فطيرة خضار").ToList();
    var juices = allSeededItems.Where(i => i.Category.Name == "عصائر").ToList();
    var dupHandled = pastryChicken.Count == 1 && pastryChicken[0].Price == 4500m
        && pastryVeg.Count == 1 && pastryVeg[0].Price == 3500m
        && juices.Count(i => i.Name == "عصير كاكا (1200 ر.ي)" && i.Price == 1200m) == 1
        && juices.Count(i => i.Name == "عصير كاكا (2500 ر.ي)" && i.Price == 2500m) == 1
        && juices.Count(i => i.Name == "عصير حليب بالموز (1500 ر.ي)" && i.Price == 1500m) == 1
        && juices.Count(i => i.Name == "عصير حليب بالموز (1000 ر.ي)" && i.Price == 1000m) == 1;

    // 3) Second run adds zero rows
    await seeder.SeedAsync();
    var catCount2 = await sDb.FoodCategories.CountAsync();
    var itemCount2 = await sDb.FoodItems.CountAsync();
    Console.WriteLine($"TEST_SEED_TWICE: Roles={roleCount}, Settings={settingCount}, Cats={catCount1}->{catCount2}, Items={itemCount1}->{itemCount2}, UnitsOk={allUnitsValid}, DupHandled={dupHandled}");

    if (roleCount != 2 || settingCount != 1 || catCount1 != 22 || itemCount1 != 207
        || catCount2 != 22 || itemCount2 != 207 || !allUnitsValid || !dupHandled)
    {
        Console.Error.WriteLine("Menu/Baseline first+second seed validation failed!");
        return 1;
    }

    // 4) Admin modifications + pre-existing unrelated item + archived item preservation
    var setting = await sDb.SystemSettings.SingleAsync(x => x.Id == SystemDefaults.SystemSettingId);
    setting.DailyBudget = 6500m;
    setting.AllowedBudgetExcess = 1000m;
    setting.OpeningTime = new TimeOnly(8, 0);
    setting.RestaurantName = "Test Restaurant";

    var preDrinks = new FoodCategory { Name = "المشروبات", IsActive = true };
    sDb.FoodCategories.Add(preDrinks);
    await sDb.SaveChangesAsync();

    var preCola = new FoodItem { FoodCategoryId = preDrinks.Id, Name = "شروب كوكو كولا", Unit = "حبة", Price = 500m, IsAvailable = true, IsArchived = false };
    sDb.FoodItems.Add(preCola);

    var modCat = await sDb.FoodCategories.SingleAsync(c => c.Name == "إضافات");
    modCat.IsActive = false;
    modCat.ImagePath = "categories/addons.webp";

    var modBurger = await sDb.FoodItems.SingleAsync(i => i.Name == "برجر لحم غنمي");
    modBurger.Price = 6200m;
    modBurger.IsAvailable = false;
    modBurger.ImagePath = "items/burger.webp";

    var archivedZinger = await sDb.FoodItems.SingleAsync(i => i.Name == "سندوتش زنجر");
    archivedZinger.IsAvailable = false;
    archivedZinger.IsArchived = true;
    await sDb.SaveChangesAsync();

    // 5) Normalized pre-existing category match (extra whitespace) should not duplicate or add items when re-seeded
    await sDb.Database.ExecuteSqlRawAsync("UPDATE [FoodCategories] SET [Name] = N'  السندوتشات  ' WHERE [Name] = N'السندوتشات';");

    await seeder.SeedAsync();
    sDb.ChangeTracker.Clear();

    var catCountAfterReseed = await sDb.FoodCategories.AsNoTracking().CountAsync();
    var itemCountAfterReseed = await sDb.FoodItems.AsNoTracking().CountAsync();
    var afterReseed = await sDb.SystemSettings.AsNoTracking().SingleAsync(x => x.Id == SystemDefaults.SystemSettingId);
    var afterPreCola = await sDb.FoodItems.AsNoTracking().SingleAsync(i => i.Id == preCola.Id);
    var afterModCat = await sDb.FoodCategories.AsNoTracking().SingleAsync(c => c.Id == modCat.Id);
    var afterBurger = await sDb.FoodItems.AsNoTracking().SingleAsync(i => i.Id == modBurger.Id);
    var afterZingerCount = await sDb.FoodItems.AsNoTracking().CountAsync(i => i.Name == "سندوتش زنجر");
    var afterZinger = await sDb.FoodItems.AsNoTracking().SingleAsync(i => i.Id == archivedZinger.Id);
    var afterSandwichesCats = await sDb.FoodCategories.AsNoTracking().CountAsync(c => c.Name.Contains("السندوتشات"));

    var preserved = catCountAfterReseed == 23
        && itemCountAfterReseed == 208
        && afterReseed.DailyBudget == 6500m
        && afterReseed.AllowedBudgetExcess == 1000m
        && afterReseed.OpeningTime == new TimeOnly(8, 0)
        && afterReseed.RestaurantName == "Test Restaurant"
        && afterPreCola.Name == "شروب كوكو كولا"
        && afterPreCola.Unit == "حبة"
        && afterPreCola.Price == 500m
        && !afterModCat.IsActive
        && afterModCat.ImagePath == "categories/addons.webp"
        && afterBurger.Price == 6200m
        && !afterBurger.IsAvailable
        && afterBurger.ImagePath == "items/burger.webp"
        && afterZingerCount == 1
        && afterZinger.IsArchived
        && !afterZinger.IsAvailable
        && afterSandwichesCats == 1;
    Console.WriteLine($"TEST_SEED_PRESERVES_ADMIN_PREEXISTING_ARCHIVED: {preserved}");

    if (!preserved)
    {
        Console.Error.WriteLine("Additional seeding validation failed!");
        return 1;
    }

    await sDb.Database.ExecuteSqlRawAsync(
        "DELETE FROM [FoodItems]; DELETE FROM [FoodCategories]; DELETE FROM [SystemSettings]; DELETE FROM [AspNetRoles];");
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

// === GROUP H: ORDER PAYMENTS EXTENSION TESTS (DB-061 .. DB-089) ===
await RunIsolatedAsync("DB-061", "Valid OrderPayment collection insertion preserves exact fields", "OrderPayments valid collection", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 1), 5300m, 5000m);
    var opId = Guid.NewGuid();
    var ts = new DateTime(2027, 2, 1, 8, 5, 0, DateTimeKind.Utc);
    var payment = OrderPayment.CreateCollection(opId, g.order.Id, g.order.OrderRevision, 300m, g.admin.Id, ts, "  Cash collected  ");
    db.OrderPayments.Add(payment);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.OrderPayments.AsNoTracking().SingleAsync(x => x.Id == payment.Id);
    if (reloaded.OperationId != opId || reloaded.TransactionType != PaymentTransactionType.Collection || reloaded.ReversedPaymentId is not null || reloaded.Amount != 300m || reloaded.Note != "Cash collected" || reloaded.OccurredAtUtc != ts)
        throw new Exception("Reloaded OrderPayment collection mismatch.");
    return $"Collection #{reloaded.Id} saved: Amount={reloaded.Amount:0.00}, OpId={reloaded.OperationId}";
});

await RunIsolatedAsync("DB-062", "Valid OrderPayment reversal insertion references original collection", "OrderPayments valid reversal", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 2), 5400m, 5000m);
    var ts1 = new DateTime(2027, 2, 2, 8, 5, 0, DateTimeKind.Utc);
    var ts2 = new DateTime(2027, 2, 2, 8, 10, 0, DateTimeKind.Utc);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, g.order.OrderRevision, 400m, g.admin.Id, ts1);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    var rev = OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, g.order.OrderRevision, 400m, col.Id, g.admin.Id, ts2, "Recorded on wrong employee");
    db.OrderPayments.Add(rev);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.OrderPayments.AsNoTracking().SingleAsync(x => x.Id == rev.Id);
    if (reloaded.TransactionType != PaymentTransactionType.Reversal || reloaded.ReversedPaymentId != col.Id || reloaded.Amount != 400m)
        throw new Exception("Reloaded OrderPayment reversal mismatch.");
    return $"Reversal #{reloaded.Id} reversed Collection #{col.Id}";
});

await RunIsolatedAsync("DB-063", "Zero amount OrderPayment must be rejected by CHECK constraint", "CK_OrderPayments_Amount_Positive", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 3), 5300m, 5000m);
    try
    {
        OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 0m, g.admin.Id, DateTime.UtcNow);
        throw new Exception("Factory allowed zero amount!");
    }
    catch (ArgumentOutOfRangeException) { }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,0.00,1,NULL,{2},SYSUTCDATETIME(),NULL)",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("SQL zero amount succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-064", "Negative amount OrderPayment must be rejected by CHECK constraint", "CK_OrderPayments_Amount_Positive", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 4), 5300m, 5000m);
    try
    {
        OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, -50m, g.admin.Id, DateTime.UtcNow);
        throw new Exception("Factory allowed negative amount!");
    }
    catch (ArgumentOutOfRangeException) { }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,-50.00,1,NULL,{2},SYSUTCDATETIME(),NULL)",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("SQL negative amount succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-065", "Zero OrderRevision must be rejected by CHECK constraint", "CK_OrderPayments_OrderRevision_Positive", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 5), 5300m, 5000m);
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},0,300.00,1,NULL,{2},SYSUTCDATETIME(),NULL)",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("SQL zero OrderRevision succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-066", "Negative OrderRevision must be rejected by CHECK constraint", "CK_OrderPayments_OrderRevision_Positive", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 6), 5300m, 5000m);
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},-1,300.00,1,NULL,{2},SYSUTCDATETIME(),NULL)",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("SQL negative OrderRevision succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-067", "Invalid TransactionType enum value must be rejected", "CK_OrderPayments_TransactionType_Valid", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 7), 5300m, 5000m);
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,300.00,99,NULL,{2},SYSUTCDATETIME(),N'Valid reason')",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("Invalid TransactionType 99 succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547 && (ex.Message.Contains("CK_OrderPayments_TransactionType_Valid", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("CK_OrderPayments_TransactionType_ReversedPayment", StringComparison.OrdinalIgnoreCase)))
    {
        return AssertSqlError(ex, 547);
    }
});

await RunIsolatedAsync("DB-068", "Collection with non-null ReversedPaymentId must be rejected", "CK_OrderPayments_TransactionType_ReversedPayment", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 8), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,300.00,1,{2},{3},SYSUTCDATETIME(),NULL)",
            Guid.NewGuid(), g.order.Id, col.Id, g.admin.Id);
        throw new Exception("Collection with ReversedPaymentId succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-069", "Reversal with null ReversedPaymentId must be rejected", "CK_OrderPayments_TransactionType_ReversedPayment", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 9), 5300m, 5000m);
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,300.00,2,NULL,{2},SYSUTCDATETIME(),N'Valid reason')",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("Reversal with NULL ReversedPaymentId succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-070", "Self-referencing OrderPayment where ReversedPaymentId = Id must be rejected", "CK_OrderPayments_SelfReference_NotEqual", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 10), 5300m, 5000m);
    try
    {
        await db.Database.ExecuteSqlRawAsync(@"
            SET IDENTITY_INSERT [OrderPayments] ON;
            BEGIN TRY
                INSERT INTO [OrderPayments] ([Id],[OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note])
                VALUES (999999,{0},{1},1,300.00,2,999999,{2},SYSUTCDATETIME(),N'Self ref');
            END TRY
            BEGIN CATCH
                SET IDENTITY_INSERT [OrderPayments] OFF;
                THROW;
            END CATCH
            SET IDENTITY_INSERT [OrderPayments] OFF;",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("Self-reference ReversedPaymentId = Id succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-071", "Empty OperationId must be rejected by factory and CHECK constraint", "CK_OrderPayments_OperationId_NotEmpty", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 11), 5300m, 5000m);
    try
    {
        OrderPayment.CreateCollection(Guid.Empty, g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
        throw new Exception("Factory allowed Guid.Empty!");
    }
    catch (ArgumentException) { }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,300.00,1,NULL,{2},SYSUTCDATETIME(),NULL)",
            Guid.Empty, g.order.Id, g.admin.Id);
        throw new Exception("SQL empty OperationId succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-072", "Duplicate OperationId must be rejected by unique index", "UX_OrderPayments_OperationId", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 12), 5300m, 5000m);
    var opId = Guid.NewGuid();
    db.OrderPayments.Add(OrderPayment.CreateCollection(opId, g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow));
    await db.SaveChangesAsync();

    db.OrderPayments.Add(OrderPayment.CreateCollection(opId, g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow));
    try { await db.SaveChangesAsync(); throw new Exception("Duplicate OperationId succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 2601, 2627); }
});

await RunIsolatedAsync("DB-073", "Schema permits multiple collections with distinct OperationIds structurally", "No unique constraint on (OrderId, OrderRevision)", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 13), 5300m, 5000m);
    db.OrderPayments.AddRange(
        OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, new DateTime(2027, 2, 13, 8, 1, 0, DateTimeKind.Utc)),
        OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, new DateTime(2027, 2, 13, 8, 2, 0, DateTimeKind.Utc)));
    await db.SaveChangesAsync();
    var count = await db.OrderPayments.CountAsync(x => x.OrderId == g.order.Id);
    if (count != 2) throw new Exception($"Expected 2 rows structurally, got {count}");
    return "2 distinct-OperationId collections persisted structurally (service lock governs active uniqueness)";
});

await RunIsolatedAsync("DB-074", "Reversal without reason (NULL) must be rejected", "CK_OrderPayments_ReversalReason_Required", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 14), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,300.00,2,{2},{3},SYSUTCDATETIME(),NULL)",
            Guid.NewGuid(), g.order.Id, col.Id, g.admin.Id);
        throw new Exception("Reversal with NULL Note succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-075", "Reversal with empty string reason must be rejected", "CK_OrderPayments_ReversalReason_Required", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 15), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    try
    {
        OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, g.admin.Id, DateTime.UtcNow, string.Empty);
        throw new Exception("Factory allowed empty reversal reason!");
    }
    catch (ArgumentException) { }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,300.00,2,{2},{3},SYSUTCDATETIME(),N'')",
            Guid.NewGuid(), g.order.Id, col.Id, g.admin.Id);
        throw new Exception("Reversal with empty Note succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-076", "Reversal with whitespace-only reason (spaces, tab, nbsp) must be rejected", "CK_OrderPayments_ReversalReason_Required", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 16), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    foreach (var ws in new[] { "   ", "\t\r\n", "\u00A0\u2003" })
    {
        try
        {
            OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, g.admin.Id, DateTime.UtcNow, ws);
            throw new Exception("Factory allowed whitespace reversal reason!");
        }
        catch (ArgumentException) { }
    }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,300.00,2,{2},{3},SYSUTCDATETIME(),N'   ' + NCHAR(9) + NCHAR(160))",
            Guid.NewGuid(), g.order.Id, col.Id, g.admin.Id);
        throw new Exception("Reversal with SQL whitespace Note succeeded!");
    }
    catch (SqlException ex) when (ex.Number == 547) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-077", "Duplicate reversal referencing the same collection must be rejected", "UX_OrderPayments_ReversedPaymentId", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 17), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    db.OrderPayments.Add(OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, g.admin.Id, DateTime.UtcNow, "First reversal"));
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    db.OrderPayments.Add(OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, g.admin.Id, DateTime.UtcNow, "Duplicate reversal"));
    try { await db.SaveChangesAsync(); throw new Exception("Duplicate reversal succeeded!"); }
    catch (DbUpdateException ex)
    {
        var msg = AssertSqlError(ex, 2601, 2627);
        if (!msg.Contains("UX_OrderPayments_ReversedPaymentId", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected UX_OrderPayments_ReversedPaymentId, got: {msg}");
        return msg;
    }
});

await RunIsolatedAsync("DB-078", "Nonexistent OrderId must be rejected by foreign key", "FK_OrderPayments_Orders_OrderId", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 18), 5300m, 5000m);
    db.OrderPayments.Add(OrderPayment.CreateCollection(Guid.NewGuid(), 9999999, 1, 300m, g.admin.Id, DateTime.UtcNow));
    try { await db.SaveChangesAsync(); throw new Exception("Nonexistent OrderId succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-079", "Nonexistent PerformedByUserId must be rejected by foreign key", "FK_OrderPayments_AspNetUsers_PerformedByUserId", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 19), 5300m, 5000m);
    db.OrderPayments.Add(OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, Guid.NewGuid(), DateTime.UtcNow));
    try { await db.SaveChangesAsync(); throw new Exception("Nonexistent PerformedByUserId succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-080", "Nonexistent ReversedPaymentId must be rejected by self foreign key", "FK_OrderPayments_OrderPayments_ReversedPaymentId", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 20), 5300m, 5000m);
    db.OrderPayments.Add(OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, 9999999, g.admin.Id, DateTime.UtcNow, "Missing target"));
    try { await db.SaveChangesAsync(); throw new Exception("Nonexistent ReversedPaymentId succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-081", "Legitimate recollection after reversal succeeds on same (OrderId, OrderRevision)", "Collection -> Reversal -> Collection", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 21), 5450m, 5000m);
    var c1 = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 450m, g.admin.Id, new DateTime(2027, 2, 21, 8, 1, 0, DateTimeKind.Utc), "Entry 1");
    db.OrderPayments.Add(c1);
    await db.SaveChangesAsync();

    var r1 = OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 450m, c1.Id, g.admin.Id, new DateTime(2027, 2, 21, 8, 2, 0, DateTimeKind.Utc), "Wrong admin");
    db.OrderPayments.Add(r1);
    await db.SaveChangesAsync();

    var c2 = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 450m, g.admin.Id, new DateTime(2027, 2, 21, 8, 3, 0, DateTimeKind.Utc), "Recollected");
    db.OrderPayments.Add(c2);
    await db.SaveChangesAsync();

    var net = await db.OrderPayments
        .Where(p => p.OrderId == g.order.Id && p.OrderRevision == g.order.OrderRevision)
        .SumAsync(p => p.TransactionType == PaymentTransactionType.Collection ? p.Amount : -p.Amount);
    if (net != 450m) throw new Exception($"Expected net 450.00, got {net}");
    return $"Collection #{c1.Id} -> Reversal #{r1.Id} -> Collection #{c2.Id} yielded net {net:0.00}";
});

await RunIsolatedAsync("DB-082", "Parent deletion (Order, ApplicationUser, Original OrderPayment) blocked by NoAction", "Non-cascading financial FKs", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 22), 5300m, 5000m);
    var collector = new ApplicationUser
    {
        Id = Guid.NewGuid(),
        UserName = $"col_{Guid.NewGuid():N}"[..16],
        NormalizedUserName = $"COL_{Guid.NewGuid():N}"[..16],
        FullName = "Collector Admin",
        Gender = Gender.Male,
        PhoneNumber = "777000888",
        SecurityStamp = Guid.NewGuid().ToString()
    };
    db.Users.Add(collector);
    await db.SaveChangesAsync();

    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, collector.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();
    var rev = OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, collector.Id, DateTime.UtcNow, "Reversal");
    db.OrderPayments.Add(rev);
    await db.SaveChangesAsync();

    await db.Database.ExecuteSqlRawAsync("DELETE FROM [OrderItems] WHERE [OrderId] = {0}", g.order.Id);

    string orderDel;
    try { await db.Database.ExecuteSqlRawAsync("DELETE FROM [Orders] WHERE [Id] = {0}", g.order.Id); throw new Exception("Order delete succeeded!"); }
    catch (SqlException ex) when (ex.Number == 547 && ex.Message.Contains("FK_OrderPayments_Orders_OrderId", StringComparison.OrdinalIgnoreCase)) { orderDel = AssertSqlError(ex, 547); }

    string userDel;
    try { await db.Database.ExecuteSqlRawAsync("DELETE FROM [AspNetUsers] WHERE [Id] = {0}", collector.Id); throw new Exception("User delete succeeded!"); }
    catch (SqlException ex) when (ex.Number == 547 && ex.Message.Contains("FK_OrderPayments_AspNetUsers_PerformedByUserId", StringComparison.OrdinalIgnoreCase)) { userDel = AssertSqlError(ex, 547); }

    string payDel;
    try { await db.Database.ExecuteSqlRawAsync("DELETE FROM [OrderPayments] WHERE [Id] = {0}", col.Id); throw new Exception("Parent collection delete succeeded!"); }
    catch (SqlException ex) when (ex.Number == 547 && ex.Message.Contains("FK_OrderPayments_OrderPayments_ReversedPaymentId", StringComparison.OrdinalIgnoreCase)) { payDel = AssertSqlError(ex, 547); }

    return $"Order: {orderDel} | User: {userDel} | OriginalPayment: {payDel}";
});

await RunIsolatedAsync("DB-083", "OrderPayment modification rejected through synchronous SaveChanges", "AppendOnlySaveChangesInterceptor (Sync Update)", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 23), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow, "Original");
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    db.Entry(col).Property(x => x.Note).CurrentValue = "Tampered";
    db.Entry(col).State = EntityState.Modified;
    try { db.SaveChanges(); throw new Exception("Sync update succeeded!"); }
    catch (InvalidOperationException ex) { return $"Sync update blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-084", "OrderPayment deletion rejected through synchronous SaveChanges", "AppendOnlySaveChangesInterceptor (Sync Delete)", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 24), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    db.OrderPayments.Remove(col);
    try { db.SaveChanges(); throw new Exception("Sync delete succeeded!"); }
    catch (InvalidOperationException ex) { return $"Sync delete blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-085", "OrderPayment modification rejected through SaveChangesAsync", "AppendOnlySaveChangesInterceptor (Async Update)", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 25), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow, "Original");
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    db.Entry(col).Property(x => x.Amount).CurrentValue = 1m;
    db.Entry(col).State = EntityState.Modified;
    try { await db.SaveChangesAsync(); throw new Exception("Async update succeeded!"); }
    catch (InvalidOperationException ex) { return $"Async update blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-086", "OrderPayment deletion rejected through SaveChangesAsync", "AppendOnlySaveChangesInterceptor (Async Delete)", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 26), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    db.OrderPayments.Remove(col);
    try { await db.SaveChangesAsync(); throw new Exception("Async delete succeeded!"); }
    catch (InvalidOperationException ex) { return $"Async delete blocked: {ex.Message}"; }
});

await RunIsolatedAsync("DB-087", "Exact decimal(18,2) precision preserved for OrderPayment amounts", "OrderPayment.Amount decimal(18,2)", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 27), 5300.75m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300.75m, g.admin.Id, DateTime.UtcNow);
    var colSmall = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 2, 0.01m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.AddRange(col, colSmall);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var r1 = await db.OrderPayments.AsNoTracking().SingleAsync(x => x.Id == col.Id);
    var r2 = await db.OrderPayments.AsNoTracking().SingleAsync(x => x.Id == colSmall.Id);
    if (r1.Amount != 300.75m || r2.Amount != 0.01m)
        throw new Exception($"Precision loss: {r1.Amount}, {r2.Amount}");
    return $"Preserved {r1.Amount:0.00} and {r2.Amount:0.00}";
});

await RunIsolatedAsync("DB-088", "Historical OrderPayment amounts remain unchanged after menu price or setting changes", "Financial immutability across catalog/setting edits", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 2, 28), 5350m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 350m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    g.item.Price = 9000m;
    var setting = new SystemSetting { DailyBudget = 8000m };
    db.SystemSettings.Add(setting);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloadedPayment = await db.OrderPayments.AsNoTracking().SingleAsync(x => x.Id == col.Id);
    var reloadedOrderItem = await db.OrderItems.AsNoTracking().SingleAsync(x => x.OrderId == g.order.Id);
    if (reloadedPayment.Amount != 350m || reloadedOrderItem.UnitPriceSnapshot != 5350m)
        throw new Exception("Historical snapshot or payment changed!");
    return "Payment Amount=350.00 and UnitPriceSnapshot=5350.00 untouched after later edits";
});

await RunIsolatedAsync("DB-089", "Correct net collection calculations excluding non-confirmed orders and accounting for reversals", "SQL aggregation for financial reports", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 3, 1));
    g.session.BasicBudget = 5000m;
    g.session.Status = DailySessionStatus.Closed;
    g.session.ClosedAtUtc = DateTime.UtcNow;

    var emp3 = new ApplicationUser { Id = Guid.NewGuid(), UserName = $"e3_{Guid.NewGuid():N}"[..16], NormalizedUserName = $"E3_{Guid.NewGuid():N}"[..16], FullName = "Emp 3", Gender = Gender.Male, PhoneNumber = "777000333", SecurityStamp = Guid.NewGuid().ToString() };
    var emp4 = new ApplicationUser { Id = Guid.NewGuid(), UserName = $"e4_{Guid.NewGuid():N}"[..16], NormalizedUserName = $"E4_{Guid.NewGuid():N}"[..16], FullName = "Emp 4", Gender = Gender.Female, PhoneNumber = "777000444", SecurityStamp = Guid.NewGuid().ToString() };
    db.Users.AddRange(emp3, emp4);
    await db.SaveChangesAsync();

    var part3 = new DailyParticipant { DailySessionId = g.session.Id, UserId = emp3.Id, EmployeeFullNameSnapshot = emp3.FullName };
    var part4 = new DailyParticipant { DailySessionId = g.session.Id, UserId = emp4.Id, EmployeeFullNameSnapshot = emp4.FullName };
    db.DailyParticipants.AddRange(part3, part4);
    await db.SaveChangesAsync();

    var ordPaid = new Order { DailyParticipantId = g.empPart.Id, Status = OrderStatus.Confirmed, OrderRevision = 1, SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-20) };
    var ordUnpaid = new Order { DailyParticipantId = g.adminPart.Id, Status = OrderStatus.Confirmed, OrderRevision = 1, SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-15) };
    var ordZero = new Order { DailyParticipantId = part3.Id, Status = OrderStatus.Confirmed, OrderRevision = 1, SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-10) };
    var ordPending = new Order { DailyParticipantId = part4.Id, Status = OrderStatus.PendingApproval, OrderRevision = 1, SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-5) };
    db.Orders.AddRange(ordPaid, ordUnpaid, ordZero, ordPending);
    await db.SaveChangesAsync();

    db.OrderItems.AddRange(
        new OrderItem { OrderId = ordPaid.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = "Special", UnitSnapshot = "Plate", UnitPriceSnapshot = 5300m, Quantity = 1 },
        new OrderItem { OrderId = ordUnpaid.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = "Special", UnitSnapshot = "Plate", UnitPriceSnapshot = 5400m, Quantity = 1 },
        new OrderItem { OrderId = ordZero.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = "Normal", UnitSnapshot = "Plate", UnitPriceSnapshot = 4000m, Quantity = 1 },
        new OrderItem { OrderId = ordPending.Id, FoodItemId = g.item.Id, FoodItemNameSnapshot = "Pending", UnitSnapshot = "Plate", UnitPriceSnapshot = 5500m, Quantity = 1 });
    await db.SaveChangesAsync();

    var c1 = OrderPayment.CreateCollection(Guid.NewGuid(), ordPaid.Id, 1, 300m, g.admin.Id, DateTime.UtcNow.AddMinutes(-4));
    db.OrderPayments.Add(c1);
    await db.SaveChangesAsync();
    var r1 = OrderPayment.CreateReversal(Guid.NewGuid(), ordPaid.Id, 1, 300m, c1.Id, g.admin.Id, DateTime.UtcNow.AddMinutes(-3), "Typo");
    var c2 = OrderPayment.CreateCollection(Guid.NewGuid(), ordPaid.Id, 1, 300m, g.admin.Id, DateTime.UtcNow.AddMinutes(-2), "Valid");
    db.OrderPayments.AddRange(r1, c2);
    await db.SaveChangesAsync();

    var confirmedTotals = await db.Orders
        .Where(o => o.DailyParticipant.DailySessionId == g.session.Id && o.Status == OrderStatus.Confirmed)
        .Select(o => new
        {
            OrderTotal = o.Items.Sum(i => i.UnitPriceSnapshot * i.Quantity),
            Collected = o.Payments.Where(p => p.OrderRevision == o.OrderRevision)
                .Sum(p => p.TransactionType == PaymentTransactionType.Collection ? p.Amount : -p.Amount)
        })
        .ToListAsync();

    var totalMealCost = confirmedTotals.Sum(x => x.OrderTotal);
    var totalCompanyShare = confirmedTotals.Sum(x => Math.Min(x.OrderTotal, g.session.BasicBudget));
    var totalEmployeeExcess = confirmedTotals.Sum(x => Math.Max(0m, x.OrderTotal - g.session.BasicBudget));
    var totalCollected = confirmedTotals.Sum(x => x.Collected);
    var totalOutstanding = totalEmployeeExcess - totalCollected;

    if (totalMealCost != 14700m || totalCompanyShare != 14000m || totalEmployeeExcess != 700m || totalCollected != 300m || totalOutstanding != 400m)
        throw new Exception($"Totals mismatch: meal={totalMealCost}, comp={totalCompanyShare}, excess={totalEmployeeExcess}, col={totalCollected}, out={totalOutstanding}");

    return $"Meal={totalMealCost:0.00}, Company={totalCompanyShare:0.00}, Excess={totalEmployeeExcess:0.00}, Collected={totalCollected:0.00}, Outstanding={totalOutstanding:0.00}";
});

await RunIsolatedAsync("DB-090", "Unsupported fractional precision (400.001) and decimal(18,2) overflow rejected without silent rounding", "OrderPayment decimal(18,2) precision hardening", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 3, 2), 5400m, 5000m);
    try
    {
        OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 400.001m, g.admin.Id, DateTime.UtcNow);
        throw new Exception("Factory accepted >2 decimal places (400.001)!");
    }
    catch (ArgumentOutOfRangeException) { }

    try
    {
        OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 10_000_000_000_000_000.00m, g.admin.Id, DateTime.UtcNow);
        throw new Exception("Factory accepted decimal(18,2) overflow!");
    }
    catch (ArgumentOutOfRangeException) { }

    string sqlOverflowDetail;
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO [OrderPayments] ([OperationId],[OrderId],[OrderRevision],[Amount],[TransactionType],[ReversedPaymentId],[PerformedByUserId],[OccurredAtUtc],[Note]) VALUES ({0},{1},1,CAST(10000000000000000.00 AS decimal(20,2)),1,NULL,{2},SYSUTCDATETIME(),NULL)",
            Guid.NewGuid(), g.order.Id, g.admin.Id);
        throw new Exception("SQL Server accepted decimal(18,2) overflow!");
    }
    catch (SqlException ex) when (ex.Number == 8115)
    {
        sqlOverflowDetail = AssertSqlError(ex, 8115);
    }

    return $"Core rejected 400.001 & overflow; SQL rejected overflow via {sqlOverflowDetail}";
});

await RunIsolatedAsync("DB-091", "OccurredAtUtc rejects Unspecified/Local DateTimeKind and preserves UTC value across datetime2 roundtrip", "OrderPayment UTC timestamp hardening", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 3, 3), 5300m, 5000m);
    var unspec = new DateTime(2027, 3, 3, 8, 0, 0, DateTimeKind.Unspecified);
    var local = new DateTime(2027, 3, 3, 8, 0, 0, DateTimeKind.Local);

    try { OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, unspec); throw new Exception("Factory accepted DateTimeKind.Unspecified!"); }
    catch (ArgumentException) { }

    try { OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, local); throw new Exception("Factory accepted DateTimeKind.Local!"); }
    catch (ArgumentException) { }

    var utc = new DateTime(2027, 3, 3, 8, 15, 30, DateTimeKind.Utc);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, utc);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.OrderPayments.AsNoTracking().SingleAsync(x => x.Id == col.Id);
    if (reloaded.OccurredAtUtc != utc)
        throw new Exception($"UTC timestamp mismatch: expected {utc:O}, got {reloaded.OccurredAtUtc:O}");
    return $"Rejected Unspecified/Local; persisted exact UTC instant {reloaded.OccurredAtUtc:yyyy-MM-ddTHH:mm:ss.fffffff} (SQL datetime2 materializes Kind={reloaded.OccurredAtUtc.Kind})";
});

await RunIsolatedAsync("DB-092", "Reversal reason rejects >500 chars and Unicode whitespace, and accepts exact 500 chars", "OrderPayment reversal reason hardening", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 3, 4), 5300m, 5000m);
    var col = OrderPayment.CreateCollection(Guid.NewGuid(), g.order.Id, 1, 300m, g.admin.Id, DateTime.UtcNow);
    db.OrderPayments.Add(col);
    await db.SaveChangesAsync();

    try { OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, g.admin.Id, DateTime.UtcNow, new string('A', 501)); throw new Exception("Accepted 501-char reason!"); }
    catch (ArgumentException) { }

    try { OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, g.admin.Id, DateTime.UtcNow, "\u2003\u3000\u00A0"); throw new Exception("Accepted Unicode whitespace-only reason!"); }
    catch (ArgumentException) { }

    var exact500 = new string('X', 500);
    var rev = OrderPayment.CreateReversal(Guid.NewGuid(), g.order.Id, 1, 300m, col.Id, g.admin.Id, DateTime.UtcNow, exact500);
    db.OrderPayments.Add(rev);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.OrderPayments.AsNoTracking().SingleAsync(x => x.Id == rev.Id);
    if (reloaded.Note?.Length != 500) throw new Exception($"Expected length 500, got {reloaded.Note?.Length}");
    return "Rejected >500 & Unicode whitespace; persisted exact 500-char reversal reason";
});

// === GROUP I: ZERO-ORDER SESSION COMPLETION TESTS (DB-093 .. DB-102) ===
await RunIsolatedAsync("DB-093", "Valid zero-order completion (Closed -> Completed) with NULL export metadata and DeliveryFee = 0", "CK_DailySessions_ExportedStatusMetadata (AD-07)", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 1));
    g.session.Status = DailySessionStatus.Closed;
    g.session.ClosedAtUtc = DateTime.UtcNow;
    await db.SaveChangesAsync();

    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = null;
    g.session.ExportedByUserId = null;
    g.session.DeliveryFee = 0m;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = g.admin.Id;
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var reloaded = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == g.session.Id);
    if (reloaded.Status != DailySessionStatus.Completed || reloaded.ExportedAtUtc is not null || reloaded.ExportedByUserId is not null || reloaded.DeliveryFee != 0m)
        throw new Exception("Zero-order Completed session fields mismatch.");
    return "Closed -> Completed with ExportedAtUtc=NULL, ExportedByUserId=NULL, DeliveryFee=0.00 succeeded";
});

await RunIsolatedAsync("DB-094", "Exported status without export metadata must be rejected", "CK_DailySessions_ExportedStatusMetadata", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 2));
    g.session.Status = DailySessionStatus.Exported;
    g.session.ExportedAtUtc = null;
    g.session.ExportedByUserId = null;
    try { await db.SaveChangesAsync(); throw new Exception("Exported without metadata succeeded!"); }
    catch (DbUpdateException ex) when (FindSqlException(ex)?.Number == 547 && FindSqlException(ex)!.Message.Contains("CK_DailySessions_ExportedStatusMetadata", StringComparison.OrdinalIgnoreCase))
    {
        return AssertSqlError(ex, 547);
    }
});

await RunIsolatedAsync("DB-095", "Incomplete export metadata (timestamp without user, or user without timestamp) must be rejected", "CK_DailySessions_ExportMetadataPair / ExportedStatusMetadata", async (db, _) =>
{
    var g1 = await SeedGraphAsync(db, new DateOnly(2027, 4, 3));
    g1.session.Status = DailySessionStatus.Exported;
    g1.session.ExportedAtUtc = DateTime.UtcNow;
    g1.session.ExportedByUserId = null;
    string err1;
    try { await db.SaveChangesAsync(); throw new Exception("ExportedAtUtc without user succeeded!"); }
    catch (DbUpdateException ex) { err1 = AssertSqlError(ex, 547); }

    db.ChangeTracker.Clear();
    var g2 = await SeedGraphAsync(db, new DateOnly(2027, 4, 4));
    g2.session.Status = DailySessionStatus.Completed;
    g2.session.ExportedAtUtc = null;
    g2.session.ExportedByUserId = g2.admin.Id;
    g2.session.DeliveryFee = 0m;
    g2.session.CompletedAtUtc = DateTime.UtcNow;
    g2.session.CompletedByUserId = g2.admin.Id;
    string err2;
    try { await db.SaveChangesAsync(); throw new Exception("Completed with ExportedByUserId only succeeded!"); }
    catch (DbUpdateException ex) { err2 = AssertSqlError(ex, 547); }

    return $"AtOnly: {err1} | UserOnly: {err2}";
});

await RunIsolatedAsync("DB-096", "Completed session without CompletedAtUtc must be rejected (even in zero-order shape)", "CK_DailySessions_CompleteMetadataPair / CompletedRequiresDeliveryFee", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 5));
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = null;
    g.session.ExportedByUserId = null;
    g.session.DeliveryFee = 0m;
    g.session.CompletedAtUtc = null;
    g.session.CompletedByUserId = g.admin.Id;
    try { await db.SaveChangesAsync(); throw new Exception("Completed without CompletedAtUtc succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-097", "Completed session without CompletedByUserId must be rejected (even in zero-order shape)", "CK_DailySessions_CompleteMetadataPair / CompletedRequiresDeliveryFee", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 6));
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = null;
    g.session.ExportedByUserId = null;
    g.session.DeliveryFee = 0m;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = null;
    try { await db.SaveChangesAsync(); throw new Exception("Completed without CompletedByUserId succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-098", "Completed session with NULL DeliveryFee must be rejected", "CK_DailySessions_CompletedRequiresDeliveryFee / ExportedStatusMetadata", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 7));
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = null;
    g.session.ExportedByUserId = null;
    g.session.DeliveryFee = null;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = g.admin.Id;
    try { await db.SaveChangesAsync(); throw new Exception("Completed with NULL DeliveryFee succeeded!"); }
    catch (DbUpdateException ex) { return AssertSqlError(ex, 547); }
});

await RunIsolatedAsync("DB-099", "Completed session without export metadata and positive DeliveryFee (> 0) must be rejected", "CK_DailySessions_ExportedStatusMetadata", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 8));
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = null;
    g.session.ExportedByUserId = null;
    g.session.DeliveryFee = 500m;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = g.admin.Id;
    try { await db.SaveChangesAsync(); throw new Exception("Completed without export and positive DeliveryFee succeeded!"); }
    catch (DbUpdateException ex) when (FindSqlException(ex)?.Number == 547 && FindSqlException(ex)!.Message.Contains("CK_DailySessions_ExportedStatusMetadata", StringComparison.OrdinalIgnoreCase))
    {
        return AssertSqlError(ex, 547);
    }
});

await RunIsolatedAsync("DB-100", "Valid normal completion with genuine export metadata and positive DeliveryFee succeeds", "Normal Exported -> Completed path", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 9));
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = DateTime.UtcNow.AddMinutes(-30);
    g.session.ExportedByUserId = g.admin.Id;
    g.session.DeliveryFee = 1000m;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = g.admin.Id;
    await db.SaveChangesAsync();
    return $"Normal Completed saved: DeliveryFee={g.session.DeliveryFee:0.00}, ExportedBy={g.session.ExportedByUserId}";
});

await RunIsolatedAsync("DB-101", "Normal historical Exported -> Completed transition preserves export metadata and timestamps", "Historical export metadata preservation", async (db, _) =>
{
    var g = await SeedGraphAsync(db, new DateOnly(2027, 4, 10));
    var expTime = new DateTime(2027, 4, 10, 8, 5, 0, DateTimeKind.Utc);
    g.session.Status = DailySessionStatus.Exported;
    g.session.ExportedAtUtc = expTime;
    g.session.ExportedByUserId = g.admin.Id;
    await db.SaveChangesAsync();

    var compTime = new DateTime(2027, 4, 10, 10, 5, 0, DateTimeKind.Utc);
    g.session.Status = DailySessionStatus.Completed;
    g.session.DeliveryFee = 750m;
    g.session.CompletedAtUtc = compTime;
    g.session.CompletedByUserId = g.admin.Id;
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();

    var r = await db.DailySessions.AsNoTracking().SingleAsync(x => x.Id == g.session.Id);
    if (r.ExportedAtUtc != expTime || r.ExportedByUserId != g.admin.Id || r.CompletedAtUtc != compTime || r.DeliveryFee != 750m)
        throw new Exception("Normal completion altered historical export fields!");
    return $"Preserved ExportedAt={r.ExportedAtUtc:O}, CompletedAt={r.CompletedAtUtc:O}, DeliveryFee={r.DeliveryFee:0.00}";
});

await RunIsolatedAsync("DB-102", "Row-level CHECK cannot enforce absence of related Confirmed Orders (documents mandatory service lock)", "Cross-table service responsibility", async (db, _) =>
{
    var g = await SeedConfirmedExcessOrderAsync(db, new DateOnly(2027, 4, 11), 4000m, 5000m);
    g.session.Status = DailySessionStatus.Completed;
    g.session.ExportedAtUtc = null;
    g.session.ExportedByUserId = null;
    g.session.DeliveryFee = 0m;
    g.session.CompletedAtUtc = DateTime.UtcNow;
    g.session.CompletedByUserId = g.admin.Id;
    await db.SaveChangesAsync();

    var confirmedCount = await db.Orders.CountAsync(o => o.DailyParticipant.DailySessionId == g.session.Id && o.Status == OrderStatus.Confirmed);
    if (confirmedCount != 1) throw new Exception("Expected 1 confirmed order.");
    return "Confirmed DB row CHECK does not inspect child Orders table; DailySessionService must enforce ConfirmedCount==0 atomically";
});

Console.WriteLine("=== 102 INTEGRATION TEST RESULTS ===");
foreach (var r in results)
{
    Console.WriteLine($"{r.Id} | {(r.Passed ? "PASS" : "FAIL")} | {r.Constraint} | {r.Scenario} | {r.Detail}");
}

var passed = results.Count(r => r.Passed);
var failed = results.Count(r => !r.Passed);
Console.WriteLine($"SUMMARY: Planned=102, Executed={results.Count}, Passed={passed}, Failed={failed}");

using (var restoreScope = provider.CreateScope())
{
    await restoreScope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();
}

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

static async Task<(ApplicationUser emp, ApplicationUser admin, FoodCategory cat, FoodItem item, DailySession session, Order order)>
    SeedConfirmedExcessOrderAsync(ApplicationDbContext db, DateOnly date, decimal unitPrice, decimal basicBudget)
{
    var g = await SeedGraphAsync(db, date);
    g.session.BasicBudget = basicBudget;
    g.session.Status = DailySessionStatus.Closed;
    g.session.ClosedAtUtc = DateTime.UtcNow;

    var order = new Order
    {
        DailyParticipantId = g.empPart.Id,
        Status = OrderStatus.Confirmed,
        OrderRevision = 1,
        SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-10)
    };
    db.Orders.Add(order);
    await db.SaveChangesAsync();

    db.OrderItems.Add(new OrderItem
    {
        OrderId = order.Id,
        FoodItemId = g.item.Id,
        FoodItemNameSnapshot = g.item.Name,
        UnitSnapshot = g.item.Unit,
        UnitPriceSnapshot = unitPrice,
        Quantity = 1
    });
    await db.SaveChangesAsync();

    return (g.emp, g.admin, g.cat, g.item, g.session, order);
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "MasnadFood.slnx")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }

    throw new DirectoryNotFoundException("Could not locate repository root containing MasnadFood.slnx.");
}

static async Task<(int ExitCode, string StdOut, string StdErr)> RunInitToolAsync(
    string dllPath,
    string workingDirectory,
    string connectionString,
    params string[] args)
{
    var startInfo = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = workingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
    };
    startInfo.ArgumentList.Add(dllPath);
    foreach (var arg in args)
    {
        startInfo.ArgumentList.Add(arg);
    }
    startInfo.Environment["ConnectionStrings__DefaultConnection"] = connectionString;

    using var process = Process.Start(startInfo)
        ?? throw new InvalidOperationException("Failed to start dotnet process.");

    var stdOutTask = process.StandardOutput.ReadToEndAsync();
    var stdErrTask = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();

    return (process.ExitCode, await stdOutTask, await stdErrTask);
}

sealed record TestResult(string Id, string Scenario, string Constraint, bool Passed, string Detail);

sealed class MutableFakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public MutableFakeTimeProvider(DateTimeOffset initialUtcNow) => _utcNow = initialUtcNow;

    public void SetUtcNow(DateTimeOffset value) => _utcNow = value;

    public override DateTimeOffset GetUtcNow() => _utcNow;
}

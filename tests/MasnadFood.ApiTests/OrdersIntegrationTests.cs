using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class OrdersIntegrationTests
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

    private static async Task<(FoodCategory Cat, FoodItem ItemA, FoodItem ItemB, FoodItem ItemExpensive)> SeedMenuAsync(
        MasnadFoodApiFactory factory,
        SqlServerAuthTestHelper dbHelper)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var cat = new FoodCategory { Name = $"OrdCat_{suffix}", IsActive = true };
        db.FoodCategories.Add(cat);
        await db.SaveChangesAsync();
        dbHelper.TrackCategory(cat.Id);

        var itemA = new FoodItem { FoodCategoryId = cat.Id, Name = $"Kabsa_{suffix}", Unit = "Plate", Price = 2500m, IsAvailable = true };
        var itemB = new FoodItem { FoodCategoryId = cat.Id, Name = $"Salad_{suffix}", Unit = "Bowl", Price = 1000m, IsAvailable = true };
        var itemExp = new FoodItem { FoodCategoryId = cat.Id, Name = $"MixedGrill_{suffix}", Unit = "Platter", Price = 5400m, IsAvailable = true };

        db.FoodItems.AddRange(itemA, itemB, itemExp);
        await db.SaveChangesAsync();
        dbHelper.TrackItem(itemA.Id);
        dbHelper.TrackItem(itemB.Id);
        dbHelper.TrackItem(itemExp.Id);

        return (cat, itemA, itemB, itemExp);
    }

    private static async Task<DailySession> OpenTestSessionWithParticipantAsync(
        MasnadFoodApiFactory factory,
        SqlServerAuthTestHelper dbHelper,
        DateOnly businessDate,
        params ApplicationUser[] participants)
    {
        var session = await dbHelper.CreateTestDailySessionAsync(
            businessDate,
            DailySessionStatus.Open,
            new TimeOnly(8, 0),
            new TimeOnly(10, 50),
            s => s.OpenedAtUtc = DateTime.UtcNow);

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

    [Fact]
    public async Task Orders_AuthRolesEligibilityAndIdorProtection_EnforcedAcrossEndpoints()
    {
        // 06:00Z = 09:00 Asia/Aden (inside [08:00, 10:50) open window)
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 21, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("ord_adm", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin);
        var emp1 = await dbHelper.CreateTestUserAsync("ord_e1", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var emp2 = await dbHelper.CreateTestUserAsync("ord_e2", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var empIneligible = await dbHelper.CreateTestUserAsync("ord_inel", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var empTempPwd = await dbHelper.CreateTestUserAsync("ord_tmp", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Employee);

        _ = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 21), admin, emp1, emp2, empTempPwd);
        var (_, itemA, _, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var emp1Token = await LoginTokenAsync(client, emp1.UserName!, StrongPassword);
        var emp2Token = await LoginTokenAsync(client, emp2.UserName!, StrongPassword);
        var ineligToken = await LoginTokenAsync(client, empIneligible.UserName!, StrongPassword);
        var tmpToken = await LoginTokenAsync(client, empTempPwd.UserName!, StrongPassword);

        // Anonymous rejected on all endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/orders/my-today")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync("/api/v1/orders/my-today", new UpsertMyTodayOrderRequestDto([], null), ContractJsonSerializerOptions.Default)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/orders")).StatusCode);

        // MustChangePassword rejected
        var tmpRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", tmpToken);
        Assert.Equal(HttpStatusCode.Forbidden, tmpRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthPasswordChangeRequired, (await ReadProblemAsync(tmpRes)).ErrorCode);

        // Ineligible user: GET /my-today shows CanOrder=false, PUT -> 403 EMPLOYEE_NOT_ELIGIBLE
        var inelTodayRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", ineligToken);
        Assert.Equal(HttpStatusCode.OK, inelTodayRes.StatusCode);
        var inelToday = (await inelTodayRes.Content.ReadFromJsonAsync<MyTodayOrderDto>(ContractJsonSerializerOptions.Default))!;
        Assert.False(inelToday.Session.CanOrder);
        Assert.False(inelToday.CanEditDraft);

        var inelPut = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            ineligToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null));
        Assert.Equal(HttpStatusCode.Forbidden, inelPut.StatusCode);
        Assert.Equal(ApiErrorCodes.EmployeeNotEligible, (await ReadProblemAsync(inelPut)).ErrorCode);

        // Emp1 creates draft & submits; Emp2 cannot view Emp1's order (IDOR -> 403 AUTH_RESOURCE_FORBIDDEN)
        var putRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            emp1Token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var emp1Draft = (await putRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(emp1Draft.Id);

        var emp2GetEmp1 = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{emp1Draft.Id}", emp2Token);
        Assert.Equal(HttpStatusCode.Forbidden, emp2GetEmp1.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthResourceForbidden, (await ReadProblemAsync(emp2GetEmp1)).ErrorCode);

        // Employee forbidden from admin orders listing; Admin can view Emp1's order and Admin can also place own order
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders", emp1Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{emp1Draft.Id}", adminToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/999999", adminToken)).StatusCode);

        var adminPut = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            adminToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null));
        Assert.Equal(HttpStatusCode.OK, adminPut.StatusCode);
        var adminOrder = (await adminPut.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(adminOrder.Id);

        // Disabled user blocked immediately even before token expiry
        await dbHelper.SetUserActiveAsync(emp1.Id, false);
        var disabledRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", emp1Token);
        Assert.Equal(HttpStatusCode.Forbidden, disabledRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthAccountDisabled, (await ReadProblemAsync(disabledRes)).ErrorCode);
    }

    [Fact]
    public async Task Orders_DraftLifecycleRowVersionAdvanceAndConcurrency_EnforcedInSqlServer()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 22, 6, 0, 0, TimeSpan.Zero)); // Frozen timestamp!
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var emp = await dbHelper.CreateTestUserAsync("drv_emp", StrongPassword, true, false, RoleNames.Employee);
        _ = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 22), emp);
        var (_, itemA, itemB, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var token = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        // Duplicate item IDs in same order rejected with 400
        var dupRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price), new OrderLineInputDto(itemA.Id, 2, itemA.Price)], null));
        Assert.Equal(HttpStatusCode.BadRequest, dupRes.StatusCode);

        // Empty initial draft succeeds, CanSubmit == false, submit rejects ORDER_EMPTY_ITEMS
        var emptyDraftRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            token,
            new UpsertMyTodayOrderRequestDto([], null));
        Assert.Equal(HttpStatusCode.OK, emptyDraftRes.StatusCode);
        var draft0 = (await emptyDraftRes.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft0.Id);
        Assert.Equal(OrderStatus.Draft, draft0.Status);
        Assert.Empty(draft0.Items);

        var myToday0 = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", token))
            .Content.ReadFromJsonAsync<MyTodayOrderDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(myToday0.CanEditDraft);
        Assert.False(myToday0.CanSubmit);
        Assert.True(myToday0.CanCancel);

        var emptySubmitRes = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/orders/my-today/submit",
            token,
            new SubmitMyTodayOrderRequestDto(draft0.RowVersion));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, emptySubmitRes.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderEmptyItems, (await ReadProblemAsync(emptySubmitRes)).ErrorCode);

        // Omitting RowVersion when existing draft exists fails validation
        var missingRvRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null));
        Assert.Equal(HttpStatusCode.BadRequest, missingRvRes.StatusCode);

        // Updating items under identical frozen timestamp MUST advance SQL Server Orders.RowVersion!
        var put1Res = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price), new OrderLineInputDto(itemB.Id, 1, itemB.Price)], draft0.RowVersion));
        Assert.Equal(HttpStatusCode.OK, put1Res.StatusCode);
        var draft1 = (await put1Res.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.NotEqual(draft0.RowVersion, draft1.RowVersion);
        Assert.Equal(3500m, draft1.FinancialSummary.OrderTotal);

        // Updating quantity ONLY on existing items ALSO advances Orders.RowVersion
        var put2Res = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 2, itemA.Price)], draft1.RowVersion));
        Assert.Equal(HttpStatusCode.OK, put2Res.StatusCode);
        var draft2 = (await put2Res.Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.NotEqual(draft1.RowVersion, draft2.RowVersion);
        Assert.Single(draft2.Items);
        Assert.Equal(5000m, draft2.FinancialSummary.OrderTotal);

        // Stale RowVersion rejected with 409 CONCURRENCY_CONFLICT on PUT & POST submit
        var stalePutRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            "/api/v1/orders/my-today",
            token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemB.Id, 1, itemB.Price)], draft1.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, stalePutRes.StatusCode);
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, (await ReadProblemAsync(stalePutRes)).ErrorCode);

        var staleSubmitRes = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/orders/my-today/submit",
            token,
            new SubmitMyTodayOrderRequestDto(draft1.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, staleSubmitRes.StatusCode);
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, (await ReadProblemAsync(staleSubmitRes)).ErrorCode);
    }

    [Fact]
    public async Task Orders_MenuValidationPriceDriftAndHistoricalSnapshotIsolation_Enforced()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 23, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("mval_adm", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var emp = await dbHelper.CreateTestUserAsync("mval_emp", StrongPassword, true, false, RoleNames.Employee);
        var session = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 23), emp);
        var (cat, itemA, itemB, _) = await SeedMenuAsync(factory, dbHelper);

        // Also seed unavailable, archived, and inactive-category items
        FoodItem unavailItem, archivedItem, inactiveCatItem;
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inactiveCat = new FoodCategory { Name = $"Inact_{Guid.NewGuid():N}"[..12], IsActive = false };
            db.FoodCategories.Add(inactiveCat);
            await db.SaveChangesAsync();
            dbHelper.TrackCategory(inactiveCat.Id);

            unavailItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"Out_{Guid.NewGuid():N}"[..12], Unit = "Plate", Price = 1000m, IsAvailable = false };
            archivedItem = new FoodItem { FoodCategoryId = cat.Id, Name = $"Arch_{Guid.NewGuid():N}"[..12], Unit = "Plate", Price = 1000m, IsAvailable = false, IsArchived = true };
            inactiveCatItem = new FoodItem { FoodCategoryId = inactiveCat.Id, Name = $"InCat_{Guid.NewGuid():N}"[..12], Unit = "Plate", Price = 1000m, IsAvailable = true };
            db.FoodItems.AddRange(unavailItem, archivedItem, inactiveCatItem);
            await db.SaveChangesAsync();
            dbHelper.TrackItem(unavailItem.Id);
            dbHelper.TrackItem(archivedItem.Id);
            dbHelper.TrackItem(inactiveCatItem.Id);
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        // Nonexistent item -> 404; Unavailable/Archived/Inactive-category -> 422 FOOD_ITEM_UNAVAILABLE with IDs
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(999999, 1, 100m)], null))).StatusCode);

        var badItemsRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([
                new OrderLineInputDto(unavailItem.Id, 1, 1000m),
                new OrderLineInputDto(archivedItem.Id, 1, 1000m),
                new OrderLineInputDto(inactiveCatItem.Id, 1, 1000m)
            ], null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badItemsRes.StatusCode);
        var badProblem = await ReadProblemAsync(badItemsRes);
        Assert.Equal(ApiErrorCodes.FoodItemUnavailable, badProblem.ErrorCode);

        // Menu price mismatch on PUT -> 409 MENU_PRICE_CHANGED
        var mismatchPut = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, 999m)], null));
        Assert.Equal(HttpStatusCode.Conflict, mismatchPut.StatusCode);
        Assert.Equal(ApiErrorCodes.MenuPriceChanged, (await ReadProblemAsync(mismatchPut)).ErrorCode);

        // Save valid Draft at old price (2500), then Admin changes itemA price (2800) before Submit -> Submit detects MENU_PRICE_CHANGED!
        var draft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        var curItemARes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{itemA.Id}", adminToken);
        var curItemA = (await curItemARes.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        var priceUpdateRes = await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{itemA.Id}/price", adminToken,
            new UpdateFoodItemPriceRequestDto(2800m, curItemA.RowVersion));
        Assert.Equal(HttpStatusCode.OK, priceUpdateRes.StatusCode);

        var stalePriceSubmitRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", empToken,
            new SubmitMyTodayOrderRequestDto(draft.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, stalePriceSubmitRes.StatusCode);
        var priceErr = await ReadProblemAsync(stalePriceSubmitRes);
        Assert.Equal(ApiErrorCodes.MenuPriceChanged, priceErr.ErrorCode);

        // Update draft with new live price (2800) and submit -> Confirmed; then mutate menu name/price AND SystemSettings afterwards:
        // Historical OrderItem snapshots & DailySession budget MUST stay untouched!
        var updatedDraft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", empToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, 2800m)], draft.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        var submitted = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", empToken,
            new SubmitMyTodayOrderRequestDto(updatedDraft.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, submitted.Status);
        Assert.Equal(2800m, submitted.Items.Single().UnitPriceSnapshot);
        var originalItemName = submitted.Items.Single().FoodItemNameSnapshot;

        // Change global SystemSettings & Item price/name after submission
        var curSetting = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/system-settings", adminToken))
            .Content.ReadFromJsonAsync<SystemSettingDto>(ContractJsonSerializerOptions.Default))!;
        await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken,
            new UpdateSystemSettingRequestDto("Mosnad", "Other Grill", null, 1500m, 100m, new TimeOnly(8, 0), new TimeOnly(10, 50), curSetting.RowVersion));

        var curItemA2 = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{itemA.Id}", adminToken))
            .Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        await SendWithBearerAsync(client, HttpMethod.Put, $"/api/v1/food-items/{itemA.Id}", adminToken,
            new UpdateFoodItemRequestDto(cat.Id, "Completely Renamed Item", "Box", curItemA2.RowVersion));
        var curItemA3 = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{itemA.Id}", adminToken))
            .Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{itemA.Id}/price", adminToken,
            new UpdateFoodItemPriceRequestDto(4900m, curItemA3.RowVersion));

        // Reload order: snapshots & historical BasicBudget (5000) remain immutable!
        var reloaded = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{submitted.Id}", empToken))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(originalItemName, reloaded.Items.Single().FoodItemNameSnapshot);
        Assert.Equal(2800m, reloaded.Items.Single().UnitPriceSnapshot);
        Assert.Equal(session.BasicBudget, reloaded.FinancialSummary.BasicBudget);
    }

    [Fact]
    public async Task Orders_SubmissionBudgetApprovalRoutingAndMaxLimit_Enforced()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 24, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var empWithin = await dbHelper.CreateTestUserAsync("bgt_in", StrongPassword, true, false, RoleNames.Employee);
        var empExcess = await dbHelper.CreateTestUserAsync("bgt_exc", StrongPassword, true, false, RoleNames.Employee);
        var empZeroCap = await dbHelper.CreateTestUserAsync("bgt_z", StrongPassword, true, false, RoleNames.Employee);

        _ = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 24), empWithin, empExcess, empZeroCap);
        var (_, itemA, itemB, itemExp) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var tokWithin = await LoginTokenAsync(client, empWithin.UserName!, StrongPassword);
        var tokExcess = await LoginTokenAsync(client, empExcess.UserName!, StrongPassword);

        // Exactly BasicBudget (5000) -> Confirmed immediately, EmployeeShare = 0, ExcessPaymentStatus = NotRequired
        var d1 = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokWithin,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 2, itemA.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(d1.Id);
        var s1 = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokWithin,
            new SubmitMyTodayOrderRequestDto(d1.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, s1.Status);
        Assert.Equal(1, s1.OrderRevision);
        Assert.False(s1.FinancialSummary.RequiresApproval);
        Assert.Equal(0m, s1.FinancialSummary.ProjectedEmployeeExcess);
        Assert.Equal(0m, s1.FinancialSummary.EmployeeShare);
        Assert.Equal(ExcessPaymentStatus.NotRequired, s1.FinancialSummary.ExcessPaymentStatus);

        // Within AllowedBudgetExcess (5400 vs 5000 + 500) -> PendingApproval, ProjectedEmployeeExcess = 400, EmployeeShare = 0, ExcessPaymentStatus = null
        var d2 = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokExcess,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemExp.Id, 1, itemExp.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(d2.Id);
        var s2 = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokExcess,
            new SubmitMyTodayOrderRequestDto(d2.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.PendingApproval, s2.Status);
        Assert.Equal(1, s2.OrderRevision);
        Assert.True(s2.FinancialSummary.RequiresApproval);
        Assert.Equal(400m, s2.FinancialSummary.ProjectedEmployeeExcess);
        Assert.Equal(0m, s2.FinancialSummary.EmployeeShare);
        Assert.Null(s2.FinancialSummary.ExcessPaymentStatus);

        // Cannot PUT /my-today once PendingApproval (or Confirmed)
        var blockedPut = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokExcess,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemB.Id, 1, itemB.Price)], s2.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, blockedPut.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidOrderStateTransition, (await ReadProblemAsync(blockedPut)).ErrorCode);

        // Above BasicBudget + AllowedBudgetExcess (5400 + 1000 = 6400 > 5500) -> 422 ORDER_EXCEEDS_MAX_LIMIT
        var tokZeroCap = await LoginTokenAsync(client, empZeroCap.UserName!, StrongPassword);
        var overMaxRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokZeroCap,
            new UpsertMyTodayOrderRequestDto([
                new OrderLineInputDto(itemExp.Id, 1, itemExp.Price),
                new OrderLineInputDto(itemB.Id, 1, itemB.Price)
            ], null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overMaxRes.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderExceedsMaxLimit, (await ReadProblemAsync(overMaxRes)).ErrorCode);
    }

    [Fact]
    public async Task Orders_RevisionsCancelledDraftPreservationAndIdenticalApprovalOptimization_WorkCorrectly()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 25, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("rev_adm", StrongPassword, true, false, RoleNames.Admin);
        var empCancelDraft = await dbHelper.CreateTestUserAsync("rev_cd", StrongPassword, true, false, RoleNames.Employee);
        var empReviseSubmitted = await dbHelper.CreateTestUserAsync("rev_sub", StrongPassword, true, false, RoleNames.Employee);
        var empRejected = await dbHelper.CreateTestUserAsync("rev_rej", StrongPassword, true, false, RoleNames.Employee);

        _ = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 25), empCancelDraft, empReviseSubmitted, empRejected);
        var (_, itemA, itemB, itemExp) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var tokCd = await LoginTokenAsync(client, empCancelDraft.UserName!, StrongPassword);
        var tokSub = await LoginTokenAsync(client, empReviseSubmitted.UserName!, StrongPassword);
        var tokRej = await LoginTokenAsync(client, empRejected.UserName!, StrongPassword);

        // Flow 1: Draft -> Cancel (SubmittedAtUtc remains null, Rev=1) -> Revise keeps Rev=1 on first actual submission!
        var cdDraft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokCd,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(cdDraft.Id);

        // Draft cannot call /revise
        var draftReviseRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", tokCd,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], cdDraft.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, draftReviseRes.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidOrderStateTransition, (await ReadProblemAsync(draftReviseRes)).ErrorCode);

        var cdCancelled = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/cancel", tokCd,
            new ConcurrencyCommandDto(cdDraft.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Cancelled, cdCancelled.Status);
        Assert.Null(cdCancelled.SubmittedAtUtc);
        Assert.NotNull(cdCancelled.CancelledAtUtc);
        Assert.Equal(1, cdCancelled.OrderRevision);

        // Revising cancelled never-submitted draft sets SubmittedAtUtc != null while keeping OrderRevision == 1!
        var cdResubmitted = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", tokCd,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], cdCancelled.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, cdResubmitted.Status);
        Assert.Equal(1, cdResubmitted.OrderRevision);
        Assert.NotNull(cdResubmitted.SubmittedAtUtc);
        Assert.Null(cdResubmitted.CancelledAtUtc);

        // Flow 2: PendingApproval (rev 1) -> Approved Confirmed (via seeded approval) -> Identical revise keeps Rev=1 & preserves Approval!
        var subDraft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokSub,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemExp.Id, 1, itemExp.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(subDraft.Id);
        var subPending = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokSub,
            new SubmitMyTodayOrderRequestDto(subDraft.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.PendingApproval, subPending.Status);

        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ord = await db.Orders.SingleAsync(x => x.Id == subPending.Id);
            db.OrderApprovals.Add(new OrderApproval(ord.Id, 1, admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow, "Approved for test"));
            ord.Status = OrderStatus.Confirmed;
            await db.SaveChangesAsync();
        }

        var subConfirmed = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", tokSub))
            .Content.ReadFromJsonAsync<MyTodayOrderDto>(ContractJsonSerializerOptions.Default))!.Order!;
        Assert.Equal(OrderStatus.Confirmed, subConfirmed.Status);
        Assert.Single(subConfirmed.ApprovalHistory);
        Assert.Equal(400m, subConfirmed.FinancialSummary.EmployeeShare);
        Assert.Equal(ExcessPaymentStatus.Unpaid, subConfirmed.FinancialSummary.ExcessPaymentStatus);

        // Identical revise MUST NOT increment revision or invalidate existing valid approval
        var identicalRev = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", tokSub,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(itemExp.Id, 1, itemExp.Price)], subConfirmed.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Confirmed, identicalRev.Status);
        Assert.Equal(1, identicalRev.OrderRevision);
        Assert.Single(identicalRev.ApprovalHistory);

        // Material revise increments revision 1 -> 2, transitions Confirmed -> PendingApproval or Confirmed (if <= budget), preserves old approval in history!
        var materialRev = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", tokSub,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price), new OrderLineInputDto(itemB.Id, 1, itemB.Price)], identicalRev.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(2, materialRev.OrderRevision);
        Assert.Equal(OrderStatus.Confirmed, materialRev.Status);
        Assert.Equal(3500m, materialRev.FinancialSummary.OrderTotal);
        Assert.Single(materialRev.ApprovalHistory); // Rev 1 approval retained immutably!

        // Cancel previously submitted order -> Cancelled -> Revise increments revision 2 -> 3
        var subCancelled = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/cancel", tokSub,
            new ConcurrencyCommandDto(materialRev.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(OrderStatus.Cancelled, subCancelled.Status);
        Assert.NotNull(subCancelled.SubmittedAtUtc);

        var subRevAfterCancel = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", tokSub,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], subCancelled.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(3, subRevAfterCancel.OrderRevision);
        Assert.Equal(OrderStatus.Confirmed, subRevAfterCancel.Status);

        // Flow 3: Rejected order (seeded with Rejected approval) -> Revise always increments Rev 1 -> Rev 2!
        var rejDraft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", tokRej,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemExp.Id, 1, itemExp.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(rejDraft.Id);
        var rejPending = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", tokRej,
            new SubmitMyTodayOrderRequestDto(rejDraft.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;

        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ord = await db.Orders.SingleAsync(x => x.Id == rejPending.Id);
            db.OrderApprovals.Add(new OrderApproval(ord.Id, 1, admin.Id, ApprovalDecision.Rejected, 5400m, 400m, DateTime.UtcNow, "Too high"));
            ord.Status = OrderStatus.Rejected;
            await db.SaveChangesAsync();
        }

        var rejTodayDto = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-today", tokRej))
            .Content.ReadFromJsonAsync<MyTodayOrderDto>(ContractJsonSerializerOptions.Default))!;
        Assert.False(rejTodayDto.CanCancel);
        var rejReloaded = rejTodayDto.Order!;

        // Rejected orders CANNOT be cancelled directly; must use revise-and-submit!
        var cancelRejectedRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/cancel", tokRej,
            new ConcurrencyCommandDto(rejReloaded.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, cancelRejectedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.InvalidOrderStateTransition, (await ReadProblemAsync(cancelRejectedRes)).ErrorCode);

        var rejResubmitted = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/revise", tokRej,
            new ReviseAndSubmitMyOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], rejReloaded.RowVersion)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(2, rejResubmitted.OrderRevision);
        Assert.Equal(OrderStatus.Confirmed, rejResubmitted.Status);
        Assert.Single(rejResubmitted.ApprovalHistory);

        // Verify AuditLogs recorded full lifecycle actions + OrderRevisedAndSubmitted item snapshots accurately
        await using (var auditScope = factory.Services.CreateAsyncScope())
        {
            var db = auditScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var subAudits = await db.AuditLogs
                .AsNoTracking()
                .Where(a => a.EntityType == nameof(Order) && a.EntityId == subPending.Id.ToString())
                .ToListAsync();
            Assert.Contains(subAudits, a => a.Action == "OrderDraftCreated");
            Assert.Contains(subAudits, a => a.Action == "OrderSubmitted");
            Assert.Contains(subAudits, a => a.Action == "OrderCancelled");
            var revAudit = Assert.Single(subAudits.Where(a => a.Action == "OrderRevisedAndSubmitted"), a => a.NewValuesJson!.Contains("\"orderRevision\":2"));
            Assert.Contains("\"items\":", revAudit.OldValuesJson);
            Assert.Contains("\"items\":", revAudit.NewValuesJson);
        }
    }

    [Fact]
    public async Task Orders_CancellationAndCutoffTimeBoundaries_EnforceWindowClose()
    {
        // Start at 10:49:58 Aden (07:49:58Z), closing is 10:50:00
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 26, 7, 49, 58, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var emp = await dbHelper.CreateTestUserAsync("cut_emp", StrongPassword, true, false, RoleNames.Employee);
        _ = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 26), emp);
        var (_, itemA, _, _) = await SeedMenuAsync(factory, dbHelper);

        using var client = factory.CreateClient();
        var token = await LoginTokenAsync(client, emp.UserName!, StrongPassword);

        var draft = (await (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null)))
            .Content.ReadFromJsonAsync<OrderDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackOrder(draft.Id);

        // Advance to exact ClosingTime (10:50:00 Aden = 07:50:00Z) while DB session is STILL status=Open
        time.SetUtcNow(new DateTimeOffset(2026, 12, 26, 7, 50, 0, TimeSpan.Zero));

        // All mutations (PUT draft, POST submit, POST cancel) fail with 409 ORDER_CUTOFF_PASSED!
        var putAfter = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", token,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], draft.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, putAfter.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderCutoffPassed, (await ReadProblemAsync(putAfter)).ErrorCode);

        var submitAfter = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/submit", token,
            new SubmitMyTodayOrderRequestDto(draft.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, submitAfter.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderCutoffPassed, (await ReadProblemAsync(submitAfter)).ErrorCode);

        var cancelAfter = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/orders/my-today/cancel", token,
            new ConcurrencyCommandDto(draft.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, cancelAfter.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderCutoffPassed, (await ReadProblemAsync(cancelAfter)).ErrorCode);

        // No session on another date -> 409 ORDERING_SESSION_CLOSED (re-login so token is fresh at the future date)
        time.SetUtcNow(new DateTimeOffset(2026, 12, 27, 6, 0, 0, TimeSpan.Zero));
        var nextDayToken = await LoginTokenAsync(client, emp.UserName!, StrongPassword);
        var noSessionPut = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/orders/my-today", nextDayToken,
            new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null));
        Assert.Equal(HttpStatusCode.Conflict, noSessionPut.StatusCode);
        Assert.Equal(ApiErrorCodes.OrderingSessionClosed, (await ReadProblemAsync(noSessionPut)).ErrorCode);
    }

    [Fact]
    public async Task Orders_HistoryAdminFiltersLedgerConsistencyAndSecretProtection_WorkAccurately()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var admin = await dbHelper.CreateTestUserAsync("qry_adm", StrongPassword, true, false, RoleNames.Admin);
        var emp1 = await dbHelper.CreateTestUserAsync("qry_e1", StrongPassword, true, false, RoleNames.Employee);
        var emp2 = await dbHelper.CreateTestUserAsync("qry_e2", StrongPassword, true, false, RoleNames.Employee);

        var pastClosed = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 18), DailySessionStatus.Closed, new TimeOnly(8, 0), new TimeOnly(10, 50));
        var todayOpen = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 28), emp1, emp2);
        var (_, itemA, _, itemExp) = await SeedMenuAsync(factory, dbHelper);

        var secretOpId = Guid.NewGuid();
        const string secretNote = "TOP-SECRET-STAFF-PAYMENT-NOTE";

        int oPaidId, oUnpaidId, oNoExcessId, oPendingId;
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var p1Past = new DailyParticipant { DailySessionId = pastClosed.Id, UserId = emp1.Id, EmployeeFullNameSnapshot = emp1.FullName };
            var p2Past = new DailyParticipant { DailySessionId = pastClosed.Id, UserId = emp2.Id, EmployeeFullNameSnapshot = emp2.FullName };
            db.DailyParticipants.AddRange(p1Past, p2Past);
            await db.SaveChangesAsync();

            var p1Today = await db.DailyParticipants.SingleAsync(p => p.DailySessionId == todayOpen.Id && p.UserId == emp1.Id);
            var p2Today = await db.DailyParticipants.SingleAsync(p => p.DailySessionId == todayOpen.Id && p.UserId == emp2.Id);

            // Confirmed + Paid excess (with internal OperationId & Note that MUST NOT leak!)
            var oPaid = new Order
            {
                DailyParticipantId = p1Past.Id,
                Status = OrderStatus.Confirmed,
                SubmittedAtUtc = DateTime.UtcNow.AddDays(-10),
                Items = [new OrderItem { FoodItemId = itemExp.Id, FoodItemNameSnapshot = itemExp.Name, UnitSnapshot = itemExp.Unit, UnitPriceSnapshot = 5400m, Quantity = 1 }]
            };
            // Confirmed + Unpaid excess (Collection then Reversal)
            var oUnpaid = new Order
            {
                DailyParticipantId = p2Past.Id,
                Status = OrderStatus.Confirmed,
                SubmittedAtUtc = DateTime.UtcNow.AddDays(-10),
                Items = [new OrderItem { FoodItemId = itemExp.Id, FoodItemNameSnapshot = itemExp.Name, UnitSnapshot = itemExp.Unit, UnitPriceSnapshot = 5300m, Quantity = 1 }]
            };
            // Confirmed + NotRequired excess
            var oNoExcess = new Order
            {
                DailyParticipantId = p1Today.Id,
                Status = OrderStatus.Confirmed,
                SubmittedAtUtc = DateTime.UtcNow,
                Items = [new OrderItem { FoodItemId = itemA.Id, FoodItemNameSnapshot = itemA.Name, UnitSnapshot = itemA.Unit, UnitPriceSnapshot = 2500m, Quantity = 1 }]
            };
            // PendingApproval (RequiresApproval = true)
            var oPending = new Order
            {
                DailyParticipantId = p2Today.Id,
                Status = OrderStatus.PendingApproval,
                SubmittedAtUtc = DateTime.UtcNow,
                Items = [new OrderItem { FoodItemId = itemExp.Id, FoodItemNameSnapshot = itemExp.Name, UnitSnapshot = itemExp.Unit, UnitPriceSnapshot = 5250m, Quantity = 1 }]
            };

            db.Orders.AddRange(oPaid, oUnpaid, oNoExcess, oPending);
            await db.SaveChangesAsync();
            oPaidId = oPaid.Id;
            oUnpaidId = oUnpaid.Id;
            oNoExcessId = oNoExcess.Id;
            oPendingId = oPending.Id;
            dbHelper.TrackOrder(oPaidId);
            dbHelper.TrackOrder(oUnpaidId);
            dbHelper.TrackOrder(oNoExcessId);
            dbHelper.TrackOrder(oPendingId);

            db.OrderApprovals.AddRange(
                new OrderApproval(oPaidId, 1, admin.Id, ApprovalDecision.Approved, 5400m, 400m, DateTime.UtcNow.AddDays(-10), "Approved"),
                new OrderApproval(oUnpaidId, 1, admin.Id, ApprovalDecision.Approved, 5300m, 300m, DateTime.UtcNow.AddDays(-10), "Approved"));
            await db.SaveChangesAsync();

            var c1 = OrderPayment.CreateCollection(secretOpId, oPaidId, 1, 400m, admin.Id, DateTime.UtcNow, secretNote);
            var c2 = OrderPayment.CreateCollection(Guid.NewGuid(), oUnpaidId, 1, 300m, admin.Id, DateTime.UtcNow, "wrong");
            db.OrderPayments.AddRange(c1, c2);
            await db.SaveChangesAsync();
            db.OrderPayments.Add(OrderPayment.CreateReversal(Guid.NewGuid(), oUnpaidId, 1, 300m, c2.Id, admin.Id, DateTime.UtcNow, "Reversed"));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var emp1Token = await LoginTokenAsync(client, emp1.UserName!, StrongPassword);

        // MyHistory: returns ONLY emp1's orders, supports date & status filters, rejects invalid date range
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-history?fromDate=2026-12-28&toDate=2026-12-01", emp1Token)).StatusCode);

        var myHistRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/orders/my-history", emp1Token);
        Assert.Equal(HttpStatusCode.OK, myHistRes.StatusCode);
        var myHist = (await myHistRes.Content.ReadFromJsonAsync<PagedResponseDto<OrderSummaryDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(2, myHist.TotalCount);
        Assert.Equal([oNoExcessId, oPaidId], myHist.Items.Select(x => x.Id).ToArray());

        // Strict secret protection check: internal OperationId & Note NEVER exposed in employee order detail or history!
        var paidDetailRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{oPaidId}", emp1Token);
        var paidDetailRaw = await paidDetailRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretOpId.ToString("D"), paidDetailRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretNote, paidDetailRaw, StringComparison.Ordinal);
        var paidDetail = JsonSerializer.Deserialize<OrderDetailDto>(paidDetailRaw, ContractJsonSerializerOptions.Default)!;
        Assert.Equal(ExcessPaymentStatus.Paid, paidDetail.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(400m, paidDetail.FinancialSummary.CollectedExcessAmount);
        Assert.True(paidDetail.FinancialSummary.CanReverse);

        // Admin filters: ExcessPaymentStatus=Paid, Unpaid, NotRequired, RequiresApprovalOnly=true, UserId
        var adminPaid = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders?dailySessionId={pastClosed.Id}&excessPaymentStatus=Paid", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<OrderSummaryDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Single(adminPaid.Items);
        Assert.Equal(oPaidId, adminPaid.Items[0].Id);

        var adminUnpaid = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders?dailySessionId={pastClosed.Id}&excessPaymentStatus=Unpaid", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<OrderSummaryDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Single(adminUnpaid.Items);
        Assert.Equal(oUnpaidId, adminUnpaid.Items[0].Id);

        var adminReqAppr = (await (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders?businessDate=2026-12-28&requiresApprovalOnly=true", adminToken))
            .Content.ReadFromJsonAsync<PagedResponseDto<OrderSummaryDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Single(adminReqAppr.Items);
        Assert.Equal(oPendingId, adminReqAppr.Items[0].Id);

        // Corrupt ledger (extra mismatching payment row on oNoExcess) -> fails closed with 409 FINANCIAL_LEDGER_INCONSISTENT!
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.OrderPayments.Add(OrderPayment.CreateCollection(Guid.NewGuid(), oNoExcessId, 1, 50m, admin.Id, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var inconsistentDetail = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/orders/{oNoExcessId}", emp1Token);
        Assert.Equal(HttpStatusCode.Conflict, inconsistentDetail.StatusCode);
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, (await ReadProblemAsync(inconsistentDetail)).ErrorCode);
    }

    [Fact]
    public async Task Orders_SecurityLockCoordination_RejectsRevokedOrDisabledMidMutation()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 29, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        _ = await dbHelper.EnsureTestSystemSettingAsync();

        var emp = await dbHelper.CreateTestUserAsync("sec_ord", StrongPassword, true, false, RoleNames.Employee);
        _ = await OpenTestSessionWithParticipantAsync(factory, dbHelper, new DateOnly(2026, 12, 29), emp);
        var (_, itemA, _, _) = await SeedMenuAsync(factory, dbHelper);

        await using var scope = factory.Services.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var fp = scope.ServiceProvider.GetRequiredService<ITokenVersionFingerprintService>();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();

        var trackedEmp = await um.FindByIdAsync(emp.Id.ToString("D"));
        var staleTv = fp.ComputeFingerprint(emp.Id, trackedEmp!.SecurityStamp);

        // Simulate active request holding staleTv right after concurrent Logout/SecurityStamp rotation
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", emp.Id.ToString("D")),
                new Claim(SecurityPolicies.TokenVersionClaimType, staleTv)
            ], "Bearer"))
        };

        await um.UpdateSecurityStampAsync(trackedEmp);

        var ordersService = scope.ServiceProvider.GetRequiredService<IOrdersService>();
        var ex = await Assert.ThrowsAsync<UnauthorizedOperationException>(() =>
            ordersService.UpsertMyTodayDraftAsync(
                emp.Id,
                new UpsertMyTodayOrderRequestDto([new OrderLineInputDto(itemA.Id, 1, itemA.Price)], null),
                CancellationToken.None));

        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, ex.ErrorCode);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MasnadFood.Api.Features.Employees;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class AdministrationIntegrationTests
{
    private const string StrongPassword = "StrongPass!2026";
    private const string AltPassword = "BetterPass!2026";

    private static async Task<string> LoginTokenAsync(HttpClient client, string userName, string password)
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(userName, password),
            ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var dto = await res.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(dto);
        return dto.AccessToken;
    }

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ContractJsonSerializerOptions.Default);
        Assert.NotNull(problem);
        Assert.False(string.IsNullOrWhiteSpace(problem.ErrorCode));
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
        return problem;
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

    // ==================== EMPLOYEE MANAGEMENT TESTS ====================

    [Fact]
    public async Task Employees_AdminCreatesListsSearchesSortsAndSanitizes_WhileEmployeeIsForbidden()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);

        var admin = await dbHelper.CreateTestUserAsync("adm_emp", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var existingEmp = await dbHelper.CreateTestUserAsync("emp_ro", StrongPassword, true, false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, existingEmp.UserName!, StrongPassword);

        // Employee cannot access administrative endpoints
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/employees", empToken))).ErrorCode);
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/system-settings", empToken))).ErrorCode);

        // Admin creates new Employee + another Admin
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var createEmpReq = new CreateEmployeeRequestDto(
            "Zaid Al-Mansoor",
            $"zaid_{suffix}",
            "777111222",
            $"zaid_{suffix}@masnad.test",
            Gender.Male,
            RoleNames.Employee,
            StrongPassword);

        var createEmpRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken, createEmpReq);
        Assert.Equal(HttpStatusCode.Created, createEmpRes.StatusCode);
        var createRaw = await createEmpRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(StrongPassword, createRaw, StringComparison.Ordinal);
        Assert.DoesNotContain("passwordHash", createRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("securityStamp", createRaw, StringComparison.OrdinalIgnoreCase);

        var createdEmp = JsonSerializer.Deserialize<EmployeeDetailDto>(createRaw, ContractJsonSerializerOptions.Default)!;
        dbHelper.TrackUser(createdEmp.Id);
        Assert.True(createdEmp.IsActive);
        Assert.True(createdEmp.MustChangePassword);
        Assert.Equal(RoleNames.Employee, createdEmp.Role);

        // New Admin retains Admin & Employee roles (can place meals via ActiveEmployee after password change)
        var createAdmReq = new CreateEmployeeRequestDto(
            "Amina Al-Haddad",
            $"amina_{suffix}",
            "777333444",
            null,
            Gender.Female,
            RoleNames.Admin,
            StrongPassword);
        var createAdmRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken, createAdmReq);
        Assert.Equal(HttpStatusCode.Created, createAdmRes.StatusCode);
        var createdAdm = await createAdmRes.Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(createdAdm);
        dbHelper.TrackUser(createdAdm.Id);
        Assert.Equal(RoleNames.Admin, createdAdm.Role);

        // Verify newly created account requires MustChangePassword before ActiveEmployee
        var newEmpToken = await LoginTokenAsync(client, createdEmp.UserName, StrongPassword);
        Assert.Equal(
            ApiErrorCodes.AuthPasswordChangeRequired,
            (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/_test/auth/employee", newEmpToken))).ErrorCode);

        // New Admin swaps temporary password -> retains ActiveEmployee eligibility
        var newAdmTempToken = await LoginTokenAsync(client, createdAdm.UserName, StrongPassword);
        var admChgRes = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/auth/change-password",
            newAdmTempToken,
            new ChangePasswordRequestDto(StrongPassword, AltPassword, AltPassword));
        Assert.Equal(HttpStatusCode.OK, admChgRes.StatusCode);
        var newAdmActiveToken = (await admChgRes.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default))!.AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/_test/auth/employee", newAdmActiveToken)).StatusCode);

        // Duplicate username -> 409 EMPLOYEE_USERNAME_EXISTS
        var dupRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken, createEmpReq);
        Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);
        Assert.Equal(ApiErrorCodes.EmployeeUsernameExists, (await ReadProblemAsync(dupRes)).ErrorCode);

        // Invalid role -> 400 VALIDATION_ERROR
        var badRoleReq = createEmpReq with { UserName = $"badrole_{suffix}", Role = "SuperUser" };
        var badRoleRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken, badRoleReq);
        Assert.Equal(HttpStatusCode.BadRequest, badRoleRes.StatusCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(badRoleRes)).ErrorCode);

        // Search, role filter, MustChangePassword filter, pagination, sorting
        var searchRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/employees?search=zaid_{suffix}&role=Employee&mustChangePassword=true&sortBy=FullName&sortDirection=Desc", adminToken);
        Assert.Equal(HttpStatusCode.OK, searchRes.StatusCode);
        var page = await searchRes.Content.ReadFromJsonAsync<PagedResponseDto<EmployeeSummaryDto>>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(page);
        Assert.Single(page.Items);
        Assert.Equal(createdEmp.Id, page.Items[0].Id);

        // Detail endpoint has no sensitive Identity metadata
        var detailRes = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/employees/{createdEmp.Id}", adminToken);
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
        var detailRaw = await detailRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("securityStamp", detailRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passwordHash", detailRaw, StringComparison.OrdinalIgnoreCase);

        // Audit record exists without temporary password
        var audits = await dbHelper.GetAuditLogsForEntityAsync(createdEmp.Id);
        var createdAudit = Assert.Single(audits, a => a.Action == "EmployeeCreated");
        Assert.DoesNotContain(StrongPassword, createdAudit.NewValuesJson ?? string.Empty);
    }

    [Fact]
    public async Task Employees_UpdateDeactivateReactivateAndResetPassword_RotateTokensAndPreserveHistory()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);

        var admin = await dbHelper.CreateTestUserAsync("adm_upd", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var target = await dbHelper.CreateTestUserAsync("emp_upd", StrongPassword, true, false, RoleNames.Employee);

        // Seed historical DailyParticipant row before deactivation to verify history preservation
        var session = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 1), DailySessionStatus.Closed, new TimeOnly(8, 0), new TimeOnly(10, 50));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.DailyParticipants.Add(new DailyParticipant
            {
                DailySessionId = session.Id,
                UserId = target.Id,
                EmployeeFullNameSnapshot = target.FullName
            });
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var targetToken1 = await LoginTokenAsync(client, target.UserName!, StrongPassword);

        // Promote employee to Admin via PUT -> rotates SecurityStamp and revokes old token
        var updateRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            $"/api/v1/employees/{target.Id}",
            adminToken,
            new UpdateEmployeeRequestDto("Updated Target", target.UserName!, "777555666", "updated@masnad.test", Gender.Male, RoleNames.Admin));
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updatedDto = await updateRes.Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.Equal(RoleNames.Admin, updatedDto!.Role);

        // Old token is revoked due to role change SecurityStamp rotation
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/auth/me", targetToken1))).ErrorCode);

        // Re-login after update gets fresh Admin token
        var targetToken2 = await LoginTokenAsync(client, target.UserName!, StrongPassword);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, "/_test/auth/admin", targetToken2)).StatusCode);

        // Deactivate target -> invalidates targetToken2 immediately and preserves DailyParticipant history
        var deactivateRes = await SendWithBearerAsync(
            client,
            HttpMethod.Patch,
            $"/api/v1/employees/{target.Id}/status",
            adminToken,
            new SetEmployeeStatusRequestDto(false));
        Assert.Equal(HttpStatusCode.OK, deactivateRes.StatusCode);
        Assert.False((await deactivateRes.Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default))!.IsActive);
        Assert.Equal(ApiErrorCodes.AuthAccountDisabled, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/auth/me", targetToken2))).ErrorCode);

        // Reactivate target -> historical DailyParticipant remains intact
        var reactivateRes = await SendWithBearerAsync(
            client,
            HttpMethod.Patch,
            $"/api/v1/employees/{target.Id}/status",
            adminToken,
            new SetEmployeeStatusRequestDto(true));
        Assert.Equal(HttpStatusCode.OK, reactivateRes.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var partCount = await db.DailyParticipants.CountAsync(p => p.DailySessionId == session.Id && p.UserId == target.Id);
            Assert.Equal(1, partCount);
        }

        // Login with password -> ResetPassword invalidates previous password & tokens & enforces MustChangePassword
        var targetToken3 = await LoginTokenAsync(client, target.UserName!, StrongPassword);
        var resetRes = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/employees/{target.Id}/reset-password",
            adminToken,
            new ResetEmployeePasswordRequestDto(AltPassword));
        Assert.Equal(HttpStatusCode.NoContent, resetRes.StatusCode);

        // Old token revoked & old password fails
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/auth/me", targetToken3))).ErrorCode);
        var oldLoginFail = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(target.UserName!, StrongPassword), ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.Unauthorized, oldLoginFail.StatusCode);

        // New temporary password succeeds with MustChangePassword == true
        var newLoginRes = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(target.UserName!, AltPassword), ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, newLoginRes.StatusCode);
        var newLoginDto = await newLoginRes.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default);
        Assert.True(newLoginDto!.MustChangePassword);

        // Admin self-reset is rejected
        var selfReset = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/employees/{admin.Id}/reset-password", adminToken, new ResetEmployeePasswordRequestDto(AltPassword));
        Assert.Equal(HttpStatusCode.Conflict, selfReset.StatusCode);
        Assert.Equal(ApiErrorCodes.SelfPasswordResetForbidden, (await ReadProblemAsync(selfReset)).ErrorCode);

        // Verify EmployeeUpdated, EmployeeStatusChanged, EmployeePasswordReset audits exist without secret leaks
        var audits = await dbHelper.GetAuditLogsForEntityAsync(target.Id);
        Assert.Contains(audits, a => a.Action == "EmployeeUpdated");
        Assert.Contains(audits, a => a.Action == "EmployeeStatusChanged");
        var resetAudit = Assert.Single(audits, a => a.Action == "EmployeePasswordReset");
        Assert.DoesNotContain(AltPassword, resetAudit.NewValuesJson ?? string.Empty);
    }

    [Fact]
    public async Task Employees_LastActiveAdministratorProtection_AndConcurrentAdminMutations_PreserveAtLeastOneAdmin()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);

        // Exactly 1 active admin initially -> cannot demote or self-deactivate
        var soloAdmin = await dbHelper.CreateTestUserAsync("adm_solo", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        using var client = factory.CreateClient();
        var soloToken = await LoginTokenAsync(client, soloAdmin.UserName!, StrongPassword);

        var selfDeactRes = await SendWithBearerAsync(
            client,
            HttpMethod.Patch,
            $"/api/v1/employees/{soloAdmin.Id}/status",
            soloToken,
            new SetEmployeeStatusRequestDto(false));
        Assert.Equal(HttpStatusCode.Conflict, selfDeactRes.StatusCode);
        Assert.Equal(ApiErrorCodes.SelfDeactivationForbidden, (await ReadProblemAsync(selfDeactRes)).ErrorCode);

        var demoteSoloRes = await SendWithBearerAsync(
            client,
            HttpMethod.Put,
            $"/api/v1/employees/{soloAdmin.Id}",
            soloToken,
            new UpdateEmployeeRequestDto(soloAdmin.FullName, soloAdmin.UserName!, soloAdmin.PhoneNumber!, soloAdmin.Email, soloAdmin.Gender, RoleNames.Employee));
        Assert.Equal(HttpStatusCode.Conflict, demoteSoloRes.StatusCode);
        Assert.Equal(ApiErrorCodes.LastAdminProtection, (await ReadProblemAsync(demoteSoloRes)).ErrorCode);

        // Add second active admin -> Admin1 tries to deactivate Admin2 concurrently with Admin2 deactivating Admin1
        var secondAdmin = await dbHelper.CreateTestUserAsync("adm_two", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var secondToken = await LoginTokenAsync(client, secondAdmin.UserName!, StrongPassword);

        using var c1 = factory.CreateClient();
        using var c2 = factory.CreateClient();
        var t1 = SendWithBearerAsync(c1, HttpMethod.Patch, $"/api/v1/employees/{secondAdmin.Id}/status", soloToken, new SetEmployeeStatusRequestDto(false));
        var t2 = SendWithBearerAsync(c2, HttpMethod.Patch, $"/api/v1/employees/{soloAdmin.Id}/status", secondToken, new SetEmployeeStatusRequestDto(false));
        var responses = await Task.WhenAll(t1, t2);

        // Exactly one succeeds and the second is blocked (403 stale actor OR 409 LAST_ADMIN_PROTECTION)
        var statuses = responses.Select(r => (int)r.StatusCode).OrderBy(x => x).ToArray();
        Assert.Equal(200, statuses[0]);
        Assert.True(statuses[1] is 403 or 409);

        var activeAdminsRemaining = 0;
        if ((await dbHelper.ReloadUserNoTrackingAsync(soloAdmin.Id))!.IsActive) activeAdminsRemaining++;
        if ((await dbHelper.ReloadUserNoTrackingAsync(secondAdmin.Id))!.IsActive) activeAdminsRemaining++;
        Assert.Equal(1, activeAdminsRemaining);

        // Remaining active admin cannot be demoted or deactivated even by another non-self actor path; verify concurrent demotion too
        var survivingAdmin = (await dbHelper.ReloadUserNoTrackingAsync(soloAdmin.Id))!.IsActive ? soloAdmin : secondAdmin;
        await dbHelper.SetUserActiveAsync(soloAdmin.Id, true);
        await dbHelper.SetUserActiveAsync(secondAdmin.Id, true);
        var freshSoloToken = await LoginTokenAsync(client, soloAdmin.UserName!, StrongPassword);
        var freshSecondToken = await LoginTokenAsync(client, secondAdmin.UserName!, StrongPassword);

        var d1 = SendWithBearerAsync(c1, HttpMethod.Put, $"/api/v1/employees/{secondAdmin.Id}", freshSoloToken, new UpdateEmployeeRequestDto(secondAdmin.FullName, secondAdmin.UserName!, secondAdmin.PhoneNumber!, secondAdmin.Email, secondAdmin.Gender, RoleNames.Employee));
        var d2 = SendWithBearerAsync(c2, HttpMethod.Put, $"/api/v1/employees/{soloAdmin.Id}", freshSecondToken, new UpdateEmployeeRequestDto(soloAdmin.FullName, soloAdmin.UserName!, soloAdmin.PhoneNumber!, soloAdmin.Email, soloAdmin.Gender, RoleNames.Employee));
        var demoteResults = await Task.WhenAll(d1, d2);
        var demoteStatuses = demoteResults.Select(r => (int)r.StatusCode).OrderBy(x => x).ToArray();
        Assert.Equal(200, demoteStatuses[0]);
        Assert.True(demoteStatuses[1] is 401 or 403 or 409);

        // Verify at least 1 active Admin role user remains in DB
        await using var scope = factory.Services.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
        var admins = await um.GetUsersInRoleAsync(RoleNames.Admin);
        Assert.Contains(admins, a => a.IsActive);
    }

    private sealed class FaultOnEmployeeAuditInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not null
                && eventData.Context.ChangeTracker.Entries<AuditLog>()
                    .Any(e => e.State == EntityState.Added && e.Entity.Action == "EmployeeCreated"))
            {
                throw new InvalidOperationException("Simulated audit failure during employee creation.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Employees_RollbackTransaction_WhenAuditPersistenceFails()
    {
        var faultInterceptor = new FaultOnEmployeeAuditInterceptor();
        await using var factory = new MasnadFoodApiFactory(
            extraServices: services =>
            {
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>((sp, options) =>
                {
                    options.UseSqlServer(MasnadFoodApiFactory.TestConnectionString);
                    options.AddInterceptors(
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.UtcTimestampSaveChangesInterceptor>(),
                        sp.GetRequiredService<MasnadFood.EF.Interceptors.AppendOnlySaveChangesInterceptor>(),
                        faultInterceptor);
                });
            });
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var admin = await dbHelper.CreateTestUserAsync("adm_rbk", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var rollbackUserName = $"rollback_{Guid.NewGuid():N}"[..16];

        var res = await SendWithBearerAsync(
            client,
            HttpMethod.Post,
            "/api/v1/employees",
            adminToken,
            new CreateEmployeeRequestDto("Rollback Test", rollbackUserName, "777000111", null, Gender.Male, RoleNames.Employee, StrongPassword));
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.Users.AnyAsync(u => u.UserName == rollbackUserName));
    }

    // ==================== SAME-DAY ELIGIBILITY (AD-06) TESTS ====================

    [Fact]
    public async Task SameDayEligibility_OpenSessionBeforeAfterCutoffStaleAndReactivation_HandledAccurately()
    {
        // Asia/Aden is UTC+03:00 -> 06:00:00Z = 09:00:00 Asia/Aden (inside [08:00, 10:50))
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 15, 6, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);

        var admin = await dbHelper.CreateTestUserAsync("adm_ad06", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var openDate = new DateOnly(2026, 12, 15);
        var session = await dbHelper.CreateTestDailySessionAsync(openDate, DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50));

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);

        // 1. Creation during open session creates DailyParticipant
        var empDuringOpen = new CreateEmployeeRequestDto("Open Window Emp", $"open_{Guid.NewGuid():N}"[..16], "777111001", null, Gender.Male, RoleNames.Employee, StrongPassword);
        var resOpen = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken, empDuringOpen);
        Assert.Equal(HttpStatusCode.Created, resOpen.StatusCode);
        var openDto = (await resOpen.Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackUser(openDto.Id);

        // 2. Pre-disabled employee reactivated during open session gets DailyParticipant
        var reactivatedEmp = await dbHelper.CreateTestUserAsync("react_open", StrongPassword, isActive: false, mustChangePassword: true, RoleNames.Employee);
        var resReact = await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/employees/{reactivatedEmp.Id}/status", adminToken, new SetEmployeeStatusRequestDto(true));
        Assert.Equal(HttpStatusCode.OK, resReact.StatusCode);

        // 3. Re-activating an already active user does NOT create duplicate DailyParticipant
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/employees/{reactivatedEmp.Id}/status", adminToken, new SetEmployeeStatusRequestDto(true))).StatusCode);

        // 4. Before OpeningTime (04:30:00Z = 07:30:00 Asia/Aden) -> no DailyParticipant
        time.SetUtcNow(new DateTimeOffset(2026, 12, 15, 4, 30, 0, TimeSpan.Zero));
        var beforeOpenDto = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken, new CreateEmployeeRequestDto("Early Emp", $"early_{Guid.NewGuid():N}"[..16], "777111002", null, Gender.Male, RoleNames.Employee, StrongPassword))).Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackUser(beforeOpenDto.Id);

        // 5. After cutoff with stale Open status (07:50:00Z = 10:50:00 Asia/Aden) -> rejected from today's participation
        time.SetUtcNow(new DateTimeOffset(2026, 12, 15, 7, 50, 0, TimeSpan.Zero));
        var afterCutoffDto = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/employees", adminToken, new CreateEmployeeRequestDto("Late Emp", $"late_{Guid.NewGuid():N}"[..16], "777111003", null, Gender.Female, RoleNames.Employee, StrongPassword))).Content.ReadFromJsonAsync<EmployeeDetailDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackUser(afterCutoffDto.Id);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var participants = await db.DailyParticipants.AsNoTracking().Where(p => p.DailySessionId == session.Id).ToListAsync();

        Assert.Single(participants, p => p.UserId == openDto.Id);
        Assert.Single(participants, p => p.UserId == reactivatedEmp.Id);
        Assert.DoesNotContain(participants, p => p.UserId == beforeOpenDto.Id);
        Assert.DoesNotContain(participants, p => p.UserId == afterCutoffDto.Id);
    }

    [Fact]
    public async Task SameDayEligibility_ConcurrentSessionCloseLock_PreventsParticipationAfterClose()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 16, 6, 30, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);

        var admin = await dbHelper.CreateTestUserAsync("adm_lock6", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var emp = await dbHelper.CreateTestUserAsync("emp_lock6", StrongPassword, isActive: false, mustChangePassword: true, RoleNames.Employee);
        var businessDate = new DateOnly(2026, 12, 16);
        var session = await dbHelper.CreateTestDailySessionAsync(businessDate, DailySessionStatus.Open, new TimeOnly(8, 0), new TimeOnly(10, 50));

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);

        // Simulate future closing job holding MasnadFood:DailySession:{date} lock and closing session before activation reads it
        await using var closingScope = factory.Services.CreateAsyncScope();
        var closingDb = closingScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var closingTx = await closingDb.Database.BeginTransactionAsync();
        await AppLockHelper.AcquireExclusiveTransactionLockAsync(closingDb, AppLockResources.DailySession(businessDate), CancellationToken.None);

        var activationTask = SendWithBearerAsync(
            client,
            HttpMethod.Patch,
            $"/api/v1/employees/{emp.Id}/status",
            adminToken,
            new SetEmployeeStatusRequestDto(true));

        await Task.Delay(120);
        var trackedSession = await closingDb.DailySessions.SingleAsync(s => s.Id == session.Id);
        trackedSession.Status = DailySessionStatus.Closed;
        trackedSession.ClosedAtUtc = time.GetUtcNow().UtcDateTime;
        await closingDb.SaveChangesAsync();
        await closingTx.CommitAsync();

        var activationRes = await activationTask;
        Assert.Equal(HttpStatusCode.OK, activationRes.StatusCode);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await verifyDb.DailyParticipants.AnyAsync(p => p.DailySessionId == session.Id && p.UserId == emp.Id));
    }

    // ==================== SYSTEM SETTINGS TESTS ====================

    [Fact]
    public async Task SystemSettings_SingletonReadValidationSnapshotsAndAudit_WorkCorrectly()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var admin = await dbHelper.CreateTestUserAsync("adm_set", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);

        // Missing singleton row reports 404 without recreating it silently
        await dbHelper.DeleteSystemSettingIfExistsAsync();
        var missingRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/system-settings", adminToken);
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);

        // Seed singleton + historical session snapshot
        _ = await dbHelper.EnsureTestSystemSettingAsync();
        var histSession = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 2), DailySessionStatus.Closed, new TimeOnly(8, 0), new TimeOnly(10, 50));

        // Valid GET singleton
        var getRes = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/system-settings", adminToken);
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
        var current = (await getRes.Content.ReadFromJsonAsync<SystemSettingDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(SystemDefaults.SystemSettingId, current.Id);
        Assert.Equal(SystemDefaults.TimeZoneId, current.TimeZoneId);
        Assert.Equal(SystemDefaults.CurrencyCode, current.CurrencyCode);

        // Invalid inputs rejected (budget <= 0, bad precision, opening >= closing)
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken, new UpdateSystemSettingRequestDto("Mosnad", "Kitchen", null, 0m, 500m, new TimeOnly(8, 0), new TimeOnly(10, 50), current.RowVersion))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken, new UpdateSystemSettingRequestDto("Mosnad", "Kitchen", null, 5000.001m, 500m, new TimeOnly(8, 0), new TimeOnly(10, 50), current.RowVersion))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken, new UpdateSystemSettingRequestDto("Mosnad", "Kitchen", null, 5000m, 500m, new TimeOnly(11, 0), new TimeOnly(10, 50), current.RowVersion))).StatusCode);

        // Distinguish null vs zero AllowedBudgetExcess (null -> IsConfigured == false; 0m -> IsConfigured == true)
        var nullExcessRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken, new UpdateSystemSettingRequestDto("Mosnad Co", "New Kitchen", "777888999", 6000m, null, new TimeOnly(8, 30), new TimeOnly(10, 45), current.RowVersion));
        Assert.Equal(HttpStatusCode.OK, nullExcessRes.StatusCode);
        var afterNull = (await nullExcessRes.Content.ReadFromJsonAsync<SystemSettingDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Null(afterNull.AllowedBudgetExcess);
        Assert.False(afterNull.IsConfigured);

        // Stale RowVersion rejected with 409 CONCURRENCY_CONFLICT
        var staleRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken, new UpdateSystemSettingRequestDto("Mosnad Co", "New Kitchen", null, 6000m, 0m, new TimeOnly(8, 30), new TimeOnly(10, 45), current.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, staleRes.StatusCode);
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, (await ReadProblemAsync(staleRes)).ErrorCode);

        // Explicit zero excess succeeds and marks IsConfigured = true while preserving historical session snapshots
        var zeroExcessRes = await SendWithBearerAsync(client, HttpMethod.Put, "/api/v1/system-settings", adminToken, new UpdateSystemSettingRequestDto("Mosnad Co", "New Kitchen", null, 6500m, 0m, new TimeOnly(8, 30), new TimeOnly(10, 45), afterNull.RowVersion));
        Assert.Equal(HttpStatusCode.OK, zeroExcessRes.StatusCode);
        var afterZero = (await zeroExcessRes.Content.ReadFromJsonAsync<SystemSettingDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(0m, afterZero.AllowedBudgetExcess);
        Assert.True(afterZero.IsConfigured);
        Assert.Equal(SystemDefaults.TimeZoneId, afterZero.TimeZoneId);
        Assert.Equal(SystemDefaults.CurrencyCode, afterZero.CurrencyCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reloadedSession = await db.DailySessions.AsNoTracking().SingleAsync(s => s.Id == histSession.Id);
            Assert.Equal(5000m, reloadedSession.BasicBudget);
            Assert.Equal(500m, reloadedSession.AllowedBudgetExcess);
            Assert.Equal("Snapshot Kitchen", reloadedSession.RestaurantName);

            var audits = await db.AuditLogs.AsNoTracking().Where(a => a.ActorUserId == admin.Id && a.Action == "SystemSettingsUpdated").ToListAsync();
            Assert.Equal(2, audits.Count);
        }
    }

    // ==================== MENU MANAGEMENT TESTS ====================

    [Fact]
    public async Task Menu_CategoriesItemsPriceAvailabilityArchivingVisibilityAndHistoricalOrderSnapshots_WorkCorrectly()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);

        var admin = await dbHelper.CreateTestUserAsync("adm_mnu", StrongPassword, true, false, RoleNames.Admin, RoleNames.Employee);
        var employee = await dbHelper.CreateTestUserAsync("emp_mnu", StrongPassword, true, false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var adminToken = await LoginTokenAsync(client, admin.UserName!, StrongPassword);
        var empToken = await LoginTokenAsync(client, employee.UserName!, StrongPassword);

        // Create two categories + check duplicate category name (with different case/whitespace) + rename
        var cat1 = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-categories", adminToken, new CreateFoodCategoryRequestDto("Main Meals"))).Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackCategory(cat1.Id);
        var cat2 = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-categories", adminToken, new CreateFoodCategoryRequestDto("Drinks"))).Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackCategory(cat2.Id);

        var dupCatRes = await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-categories", adminToken, new CreateFoodCategoryRequestDto("  main   MEALS "));
        Assert.Equal(HttpStatusCode.Conflict, dupCatRes.StatusCode);
        Assert.Equal(ApiErrorCodes.CategoryNameExists, (await ReadProblemAsync(dupCatRes)).ErrorCode);

        var renameCatRes = await SendWithBearerAsync(client, HttpMethod.Put, $"/api/v1/food-categories/{cat2.Id}", adminToken, new UpdateFoodCategoryRequestDto("Cold Drinks"));
        Assert.Equal(HttpStatusCode.OK, renameCatRes.StatusCode);
        Assert.Equal("Cold Drinks", (await renameCatRes.Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!.Name);

        // Concurrent duplicate-name category race -> exactly one 201 and one 409
        using var c1 = factory.CreateClient();
        using var c2 = factory.CreateClient();
        var raceCatName = $"Desserts_{Guid.NewGuid():N}"[..16];
        var raceResults = await Task.WhenAll(
            SendWithBearerAsync(c1, HttpMethod.Post, "/api/v1/food-categories", adminToken, new CreateFoodCategoryRequestDto(raceCatName)),
            SendWithBearerAsync(c2, HttpMethod.Post, "/api/v1/food-categories", adminToken, new CreateFoodCategoryRequestDto(raceCatName.ToUpperInvariant())));
        var raceStatuses = raceResults.Select(r => (int)r.StatusCode).OrderBy(x => x).ToArray();
        Assert.Equal([201, 409], raceStatuses);
        foreach (var r in raceResults.Where(r => r.StatusCode == HttpStatusCode.Created))
        {
            dbHelper.TrackCategory((await r.Content.ReadFromJsonAsync<FoodCategoryDto>(ContractJsonSerializerOptions.Default))!.Id);
        }

        // Invalid category item create -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-items", adminToken, new CreateFoodItemRequestDto(999999, "Missing Cat Item", "Plate", 1500m))).StatusCode);

        // Create items & check duplicate name per category (case/space normalized) and allowed across categories
        var item1 = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-items", adminToken, new CreateFoodItemRequestDto(cat1.Id, "Chicken Mandi", "Half", 3000m, true))).Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackItem(item1.Id);
        var item2 = (await (await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-items", adminToken, new CreateFoodItemRequestDto(cat2.Id, "Chicken Mandi", "Bottle", 1000m, true))).Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        dbHelper.TrackItem(item2.Id);

        Assert.Equal(ApiErrorCodes.FoodItemNameExists, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Post, "/api/v1/food-items", adminToken, new CreateFoodItemRequestDto(cat1.Id, "chicken   mandi", "Plate", 2500m, true)))).ErrorCode);

        // Concurrent duplicate-name item race -> one 201 and one 409
        var raceItemName = $"Kabsa_{Guid.NewGuid():N}"[..14];
        var itemRace = await Task.WhenAll(
            SendWithBearerAsync(c1, HttpMethod.Post, "/api/v1/food-items", adminToken, new CreateFoodItemRequestDto(cat1.Id, raceItemName, "Plate", 3200m, true)),
            SendWithBearerAsync(c2, HttpMethod.Post, "/api/v1/food-items", adminToken, new CreateFoodItemRequestDto(cat1.Id, raceItemName.ToLowerInvariant(), "Plate", 3200m, true)));
        Assert.Equal([201, 409], itemRace.Select(r => (int)r.StatusCode).OrderBy(x => x).ToArray());
        foreach (var r in itemRace.Where(r => r.StatusCode == HttpStatusCode.Created))
        {
            dbHelper.TrackItem((await r.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!.Id);
        }

        // Seed a historical Order + OrderItem referencing item1 at 3000m BEFORE changing price & archiving
        var histSession = await dbHelper.CreateTestDailySessionAsync(new DateOnly(2026, 12, 3), DailySessionStatus.Closed, new TimeOnly(8, 0), new TimeOnly(10, 50));
        int seededOrderId;
        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var part = new DailyParticipant { DailySessionId = histSession.Id, UserId = employee.Id, EmployeeFullNameSnapshot = employee.FullName };
            db.DailyParticipants.Add(part);
            await db.SaveChangesAsync();
            var ord = new Order
            {
                DailyParticipantId = part.Id,
                Status = OrderStatus.Confirmed,
                SubmittedAtUtc = DateTime.UtcNow,
                Items =
                [
                    new OrderItem
                    {
                        FoodItemId = item1.Id,
                        FoodItemNameSnapshot = item1.Name,
                        UnitSnapshot = item1.Unit,
                        UnitPriceSnapshot = 3000m,
                        Quantity = 1
                    }
                ]
            };
            db.Orders.Add(ord);
            await db.SaveChangesAsync();
            seededOrderId = ord.Id;
            dbHelper.TrackOrder(seededOrderId);
        }

        // General PUT updates category/name/unit ONLY and never overwrites price or availability
        var updRes = await SendWithBearerAsync(client, HttpMethod.Put, $"/api/v1/food-items/{item1.Id}", adminToken, new UpdateFoodItemRequestDto(cat1.Id, "Chicken Mandi Special", "Full", item1.RowVersion));
        Assert.Equal(HttpStatusCode.OK, updRes.StatusCode);
        var updatedItem1 = (await updRes.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal("Chicken Mandi Special", updatedItem1.Name);
        Assert.Equal(3000m, updatedItem1.Price);
        Assert.True(updatedItem1.IsAvailable);

        // Stale RowVersion fails with 409 CONCURRENCY_CONFLICT
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{item1.Id}/price", adminToken, new UpdateFoodItemPriceRequestDto(4200m, item1.RowVersion)))).ErrorCode);

        // Dedicated price update succeeds and historical OrderItem snapshot stays 3000m
        var priceRes = await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{item1.Id}/price", adminToken, new UpdateFoodItemPriceRequestDto(4200m, updatedItem1.RowVersion));
        Assert.Equal(HttpStatusCode.OK, priceRes.StatusCode);
        var repriced = (await priceRes.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(4200m, repriced.Price);

        await using (var s = factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var histLine = await db.OrderItems.AsNoTracking().SingleAsync(oi => oi.OrderId == seededOrderId);
            Assert.Equal(3000m, histLine.UnitPriceSnapshot);
            Assert.Equal("Chicken Mandi", histLine.FoodItemNameSnapshot);
        }

        // Deactivate cat2 -> excludes item2 from Employee menu, GET /food-items, GET /food-items/{id}, AND GET /food-categories?includeInactive=true
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-categories/{cat2.Id}/status", adminToken, new SetFoodCategoryStatusRequestDto(false))).StatusCode);
        var empCats = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/food-categories?includeInactive=true", empToken)).Content.ReadFromJsonAsync<FoodCategoryDto[]>(ContractJsonSerializerOptions.Default))!;
        Assert.DoesNotContain(empCats, c => c.Id == cat2.Id);
        var admCats = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/food-categories?includeInactive=true", adminToken)).Content.ReadFromJsonAsync<FoodCategoryDto[]>(ContractJsonSerializerOptions.Default))!;
        Assert.Contains(admCats, c => c.Id == cat2.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{item2.Id}", empToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{item2.Id}", adminToken)).StatusCode);

        // Unavailable item1 -> hidden from Employee direct detail & active menu
        var unavailRes = await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{item1.Id}/availability", adminToken, new SetFoodItemAvailabilityRequestDto(false, repriced.RowVersion));
        Assert.Equal(HttpStatusCode.OK, unavailRes.StatusCode);
        var unavailItem1 = (await unavailRes.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;

        var menuWhileHidden = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/food-items/menu", empToken)).Content.ReadFromJsonAsync<ActiveMenuResponseDto>(ContractJsonSerializerOptions.Default))!;
        Assert.Equal(SystemDefaults.CurrencyCode, menuWhileHidden.CurrencyCode);
        Assert.DoesNotContain(menuWhileHidden.Categories.SelectMany(c => c.Items), i => i.Id == item1.Id || i.Id == item2.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/food-items/{item1.Id}", empToken)).StatusCode);

        // Archive item1 -> IsArchived=true, IsAvailable=false, prevents PUT/price/availability/duplicate-archive, hidden from Employee
        var archRes = await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/food-items/{item1.Id}/archive", adminToken, new ConcurrencyCommandDto(unavailItem1.RowVersion));
        Assert.Equal(HttpStatusCode.OK, archRes.StatusCode);
        var archived = (await archRes.Content.ReadFromJsonAsync<FoodItemDto>(ContractJsonSerializerOptions.Default))!;
        Assert.True(archived.IsArchived);
        Assert.False(archived.IsAvailable);

        Assert.Equal(ApiErrorCodes.FoodItemArchived, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Put, $"/api/v1/food-items/{item1.Id}", adminToken, new UpdateFoodItemRequestDto(cat1.Id, "X", "Y", archived.RowVersion)))).ErrorCode);
        Assert.Equal(ApiErrorCodes.FoodItemArchived, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{item1.Id}/price", adminToken, new UpdateFoodItemPriceRequestDto(5000m, archived.RowVersion)))).ErrorCode);
        Assert.Equal(ApiErrorCodes.FoodItemArchived, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Patch, $"/api/v1/food-items/{item1.Id}/availability", adminToken, new SetFoodItemAvailabilityRequestDto(true, archived.RowVersion)))).ErrorCode);
        Assert.Equal(ApiErrorCodes.FoodItemAlreadyArchived, (await ReadProblemAsync(await SendWithBearerAsync(client, HttpMethod.Post, $"/api/v1/food-items/{item1.Id}/archive", adminToken, new ConcurrencyCommandDto(archived.RowVersion)))).ErrorCode);

        // Admin paged query with IncludeArchived=true sees archived item; Employee paged query does not
        var empPaged = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/food-items?includeArchived=true", empToken)).Content.ReadFromJsonAsync<PagedResponseDto<FoodItemDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.DoesNotContain(empPaged.Items, i => i.Id == item1.Id);
        var admPaged = (await (await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/food-items?includeArchived=true", adminToken)).Content.ReadFromJsonAsync<PagedResponseDto<FoodItemDto>>(ContractJsonSerializerOptions.Default))!;
        Assert.Contains(admPaged.Items, i => i.Id == item1.Id && i.IsArchived);

        // Verify all Menu AuditLogs written cleanly
        var catAudits = await dbHelper.GetAuditLogsForEntityAsync(admin.Id);
        Assert.Contains(catAudits, a => a.Action == "FoodCategoryCreated");
        Assert.Contains(catAudits, a => a.Action == "FoodCategoryUpdated");
        Assert.Contains(catAudits, a => a.Action == "FoodCategoryStatusChanged");
        Assert.Contains(catAudits, a => a.Action == "FoodItemCreated");
        Assert.Contains(catAudits, a => a.Action == "FoodItemUpdated");
        Assert.Contains(catAudits, a => a.Action == "FoodItemPriceChanged");
        Assert.Contains(catAudits, a => a.Action == "FoodItemAvailabilityChanged");
        Assert.Contains(catAudits, a => a.Action == "FoodItemArchived");
    }

    // ==================== ENDPOINT INVENTORY VERIFICATION ====================

    [Fact]
    public async Task ProductionEndpoints_TotalRegisteredControllerRoutes_IsExactly53()
    {
        await using var prodFactory = new MasnadFoodApiFactory(
            environmentName: "Production",
            includeTestControllers: false);

        var endpointDataSource = prodFactory.Services.GetRequiredService<EndpointDataSource>();
        var controllerActions = endpointDataSource.Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.Metadata.GetMetadata<ControllerActionDescriptor>())
            .Where(d => d is not null)
            .Distinct()
            .ToArray();

        Assert.Equal(53, controllerActions.Length);
        Assert.Equal(2, controllerActions.Count(d => d!.ControllerName == "Health"));
        Assert.Equal(4, controllerActions.Count(d => d!.ControllerName == "Auth"));
        Assert.Equal(6, controllerActions.Count(d => d!.ControllerName == "Employees"));
        Assert.Equal(2, controllerActions.Count(d => d!.ControllerName == "SystemSettings"));
        Assert.Equal(4, controllerActions.Count(d => d!.ControllerName == "FoodCategories"));
        Assert.Equal(8, controllerActions.Count(d => d!.ControllerName == "FoodItems"));
        Assert.Equal(8, controllerActions.Count(d => d!.ControllerName == "DailySessions"));
        Assert.Equal(9, controllerActions.Count(d => d!.ControllerName == "Orders"));
        Assert.Equal(4, controllerActions.Count(d => d!.ControllerName == "Approvals"));
        Assert.Equal(2, controllerActions.Count(d => d!.ControllerName == "OrderPayments"));
        Assert.Equal(3, controllerActions.Count(d => d!.ControllerName == "Reports"));
        Assert.Equal(1, controllerActions.Count(d => d!.ControllerName == "AuditLogs"));
    }
}

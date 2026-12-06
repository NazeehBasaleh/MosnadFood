using System.Buffers.Text;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MasnadFood.Api.Features.Auth;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;
using JwtRegisteredClaimNames = Microsoft.IdentityModel.JsonWebTokens.JwtRegisteredClaimNames;

namespace MasnadFood.ApiTests;

[CollectionDefinition("SqlServerAuthSequential", DisableParallelization = true)]
public sealed class SqlServerAuthCollectionDefinition;

[Collection("SqlServerAuthSequential")]
public sealed class AuthenticationIntegrationTests
{
    private const string StrongPassword = "StrongPass!2026";
    private const string AltStrongPassword = "BetterPass!2026";

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ContractJsonSerializerOptions.Default);
        Assert.NotNull(problem);
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
        Assert.False(string.IsNullOrWhiteSpace(problem.ErrorCode));
        return problem;
    }

    private static async Task<LoginResponseDto> LoginViaApiAsync(HttpClient client, string userName, string password)
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(userName, password),
            ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(payload);
        return payload;
    }

    private static string BuildCustomJwt(
        DateTimeOffset now,
        TimeSpan lifetime,
        string issuer = MasnadFoodApiFactory.TestIssuer,
        string audience = MasnadFoodApiFactory.TestAudience,
        string signingKeyRaw = MasnadFoodApiFactory.TestSigningKey,
        string algorithm = SecurityAlgorithms.HmacSha256,
        string? sub = null,
        string? jti = null,
        string? tv = null,
        bool includeSub = true,
        bool includeTv = true,
        params string[] roles)
    {
        var claims = new List<Claim>();
        if (includeSub)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Sub, sub ?? Guid.NewGuid().ToString("D")));
        }

        claims.Add(new Claim(JwtRegisteredClaimNames.Jti, jti ?? Guid.NewGuid().ToString("D")));
        claims.Add(new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64));

        if (includeTv)
        {
            claims.Add(new Claim(SecurityPolicies.TokenVersionClaimType, tv ?? "dummy-tv"));
        }

        foreach (var r in roles)
        {
            claims.Add(new Claim(SecurityPolicies.RoleClaimType, r));
        }

        var credentials = string.Equals(algorithm, SecurityAlgorithms.None, StringComparison.OrdinalIgnoreCase)
            ? null
            : new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKeyRaw)), algorithm);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now.UtcDateTime,
            Expires = now.Add(lifetime).UtcDateTime,
            IssuedAt = now.UtcDateTime,
            SigningCredentials = credentials
        };

        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        return handler.CreateToken(descriptor);
    }

    // ==================== LOGIN TESTS ====================

    [Fact]
    public async Task Login_SuccessfulEmployeeAndAdmin_ReturnsJwtProfileAndAuditLog()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var employee = await dbHelper.CreateTestUserAsync("emp_ok", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var admin = await dbHelper.CreateTestUserAsync("adm_ok", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin, RoleNames.Employee);

        using var client = factory.CreateClient();

        var empLogin = await LoginViaApiAsync(client, employee.UserName!, StrongPassword);
        Assert.False(string.IsNullOrWhiteSpace(empLogin.AccessToken));
        Assert.False(empLogin.MustChangePassword);
        Assert.Equal(employee.Id, empLogin.User.UserId);
        Assert.Equal([RoleNames.Employee], empLogin.User.Roles);

        var admLogin = await LoginViaApiAsync(client, admin.UserName!, StrongPassword);
        Assert.False(string.IsNullOrWhiteSpace(admLogin.AccessToken));
        Assert.Contains(RoleNames.Admin, admLogin.User.Roles);
        Assert.Contains(RoleNames.Employee, admLogin.User.Roles);

        var empAudits = await dbHelper.GetAuditLogsForEntityAsync(employee.Id);
        Assert.Contains(empAudits, a => a.Action == "UserLoggedIn" && a.ActorUserId == employee.Id);
    }

    [Fact]
    public async Task Login_InvalidCredentials_ReturnsGeneric401WithoutEnumeratingAccounts()
    {
        await using var factory = new MasnadFoodApiFactory(maxFailedAccessAttempts: 2);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var activeUser = await dbHelper.CreateTestUserAsync("enum_act", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var disabledUser = await dbHelper.CreateTestUserAsync("enum_dis", StrongPassword, isActive: false, mustChangePassword: false, RoleNames.Employee);
        var lockedUser = await dbHelper.CreateTestUserAsync("enum_lck", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();

        // Trigger lockout on lockedUser using wrong passwords
        for (var i = 0; i < 2; i++)
        {
            var r = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(lockedUser.UserName!, "Wrong#999"), ContractJsonSerializerOptions.Default);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        // Compare responses across: nonexistent user, active + wrong pass, disabled + wrong pass, locked + wrong pass
        var resUnknown = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto("nonexistent_xyz_999", "Wrong#999"), ContractJsonSerializerOptions.Default);
        var resActiveWrong = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(activeUser.UserName!, "Wrong#999"), ContractJsonSerializerOptions.Default);
        var resDisabledWrong = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(disabledUser.UserName!, "Wrong#999"), ContractJsonSerializerOptions.Default);
        var resLockedWrong = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(lockedUser.UserName!, "Wrong#999"), ContractJsonSerializerOptions.Default);

        ApiProblemDetails[] problems =
        [
            await ReadProblemAsync(resUnknown),
            await ReadProblemAsync(resActiveWrong),
            await ReadProblemAsync(resDisabledWrong),
            await ReadProblemAsync(resLockedWrong)
        ];

        foreach (var p in problems)
        {
            Assert.Equal(401, p.Status);
            Assert.Equal(ApiErrorCodes.AuthInvalidCredentials, p.ErrorCode);
            Assert.Equal(problems[0].Title, p.Title);
            Assert.Equal(problems[0].Detail, p.Detail);
        }

        var reloaded = await dbHelper.ReloadUserNoTrackingAsync(activeUser.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(1, reloaded.AccessFailedCount);
    }

    [Fact]
    public async Task Login_DisabledAccountWithValidPassword_Returns403WithoutIssuingToken()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var disabled = await dbHelper.CreateTestUserAsync("dis_valid", StrongPassword, isActive: false, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(disabled.UserName!, StrongPassword),
            ContractJsonSerializerOptions.Default);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(ApiErrorCodes.AuthAccountDisabled, problem.ErrorCode);
        Assert.Empty(await dbHelper.GetAuditLogsForEntityAsync(disabled.Id));
    }

    [Fact]
    public async Task Login_LockoutThresholdExpirationAndResetBehavior_WorkCorrectly()
    {
        await using var factory = new MasnadFoodApiFactory(maxFailedAccessAttempts: 3, defaultLockoutSeconds: 1);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var user = await dbHelper.CreateTestUserAsync("lck_exp", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var resetUser = await dbHelper.CreateTestUserAsync("lck_rst", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();

        // 2 wrong attempts followed by 1 valid login resets AccessFailedCount
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(resetUser.UserName!, "Wrong#111"), ContractJsonSerializerOptions.Default)).StatusCode);
        }

        _ = await LoginViaApiAsync(client, resetUser.UserName!, StrongPassword);
        var afterReset = await dbHelper.ReloadUserNoTrackingAsync(resetUser.Id);
        Assert.NotNull(afterReset);
        Assert.Equal(0, afterReset.AccessFailedCount);

        // 3 wrong attempts lock the account
        for (var i = 0; i < 3; i++)
        {
            var r = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(user.UserName!, "Wrong#111"), ContractJsonSerializerOptions.Default);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        // Valid credentials during lockout disclose 423 AUTH_LOCKED_OUT
        var lockedRes = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequestDto(user.UserName!, StrongPassword), ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.Locked, lockedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthLockedOut, (await ReadProblemAsync(lockedRes)).ErrorCode);

        // Wait for configured 1-second Identity lockout window to expire
        await Task.Delay(TimeSpan.FromMilliseconds(1250));

        var unlockedRes = await LoginViaApiAsync(client, user.UserName!, StrongPassword);
        Assert.False(string.IsNullOrWhiteSpace(unlockedRes.AccessToken));
        var afterUnlock = await dbHelper.ReloadUserNoTrackingAsync(user.Id);
        Assert.NotNull(afterUnlock);
        Assert.Equal(0, afterUnlock.AccessFailedCount);
    }

    [Fact]
    public async Task Login_MustChangePasswordAndRateLimit_EnforcedCorrectly()
    {
        await using var factory = new MasnadFoodApiFactory(
            rateLimitingEnabled: true,
            loginPermitLimit: 2,
            generalPermitLimit: 100);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var tempUser = await dbHelper.CreateTestUserAsync("must_chg", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Employee);

        using var client = factory.CreateClient();
        var login = await LoginViaApiAsync(client, tempUser.UserName!, StrongPassword);
        Assert.True(login.MustChangePassword);
        Assert.True(login.User.MustChangePassword);

        // Second login fits limit 2
        _ = await LoginViaApiAsync(client, tempUser.UserName!, StrongPassword);

        // Third login exceeds login policy (permit = 2)
        var limited = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(tempUser.UserName!, StrongPassword),
            ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Equal(ApiErrorCodes.RateLimitExceeded, (await ReadProblemAsync(limited)).ErrorCode);
    }

    // ==================== JWT VALIDATION TESTS ====================

    [Fact]
    public async Task JwtValidation_ValidExpiredSignatureIssuerAudienceAlgClaimsAndFingerprint_Enforced()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero));
        await using var factory = new MasnadFoodApiFactory(
            accessTokenLifetimeMinutes: 60,
            clockSkewSeconds: 30,
            customTimeProvider: time);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var user = await dbHelper.CreateTestUserAsync("jwt_val", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var login = await LoginViaApiAsync(client, user.UserName!, StrongPassword);
        var reloaded = await dbHelper.ReloadUserNoTrackingAsync(user.Id);
        Assert.NotNull(reloaded);
        var fpService = factory.Services.GetRequiredService<ITokenVersionFingerprintService>();
        var validTv = fpService.ComputeFingerprint(user.Id, reloaded.SecurityStamp);

        // Valid JWT succeeds
        using var okReq = new HttpRequestMessage(HttpMethod.Get, "/_test/auth/employee");
        okReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(okReq)).StatusCode);

        // Invalid signature
        var badSig = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), signingKeyRaw: "WrongSigningKey_AtLeast32BytesLong_ABCDEF!", sub: user.Id.ToString("D"), tv: validTv, roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, badSig, HttpStatusCode.Unauthorized)).ErrorCode);

        // Invalid issuer
        var badIss = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), issuer: "OtherIssuer", sub: user.Id.ToString("D"), tv: validTv, roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, badIss, HttpStatusCode.Unauthorized)).ErrorCode);

        // Invalid audience
        var badAud = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), audience: "OtherAudience", sub: user.Id.ToString("D"), tv: validTv, roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, badAud, HttpStatusCode.Unauthorized)).ErrorCode);

        // Invalid algorithm (HS384 instead of HS256)
        var badAlg = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), algorithm: SecurityAlgorithms.HmacSha384, sub: user.Id.ToString("D"), tv: validTv, roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, badAlg, HttpStatusCode.Unauthorized)).ErrorCode);

        // Missing sub
        var missingSub = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), includeSub: false, tv: validTv, roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, missingSub, HttpStatusCode.Unauthorized)).ErrorCode);

        // Invalid sub (non-Guid)
        var badSub = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), sub: "not-a-guid", tv: validTv, roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, badSub, HttpStatusCode.Unauthorized)).ErrorCode);

        // Missing fingerprint
        var missingTv = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), sub: user.Id.ToString("D"), includeTv: false, roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, missingTv, HttpStatusCode.Unauthorized)).ErrorCode);

        // Invalid fingerprint
        var badTv = BuildCustomJwt(time.GetUtcNow(), TimeSpan.FromMinutes(30), sub: user.Id.ToString("D"), tv: Base64Url.EncodeToString(new byte[32]), roles: RoleNames.Employee);
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await SendProtectedAndReadProblemAsync(client, badTv, HttpStatusCode.Unauthorized)).ErrorCode);

        // Oversized bearer token (> 4096 chars) rejected prior to token parsing / DB lookup
        var oversizedToken = new string('a', 4500);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await SendProtectedAndReadProblemAsync(client, oversizedToken, HttpStatusCode.Unauthorized)).ErrorCode);

        // Expired JWT after advancing time beyond lifetime + skew
        time.Advance(TimeSpan.FromMinutes(61));
        var expiredRes = await SendProtectedAsync(client, login.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredRes.StatusCode);
        Assert.True(expiredRes.Headers.Contains("WWW-Authenticate"));
        Assert.Equal(ApiErrorCodes.AuthTokenExpired, (await ReadProblemAsync(expiredRes)).ErrorCode);
    }

    [Fact]
    public async Task JwtValidation_ReflectsLiveRoleChanges_AccountDisablement_AndStampRotation()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var user = await dbHelper.CreateTestUserAsync("jwt_live", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee, RoleNames.Admin);

        using var client = factory.CreateClient();
        var login = await LoginViaApiAsync(client, user.UserName!, StrongPassword);

        // Initially AdminOnly succeeds
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/admin", login.AccessToken)).StatusCode);

        // Remove Admin role in DB without rotating SecurityStamp -> live role lookup blocks AdminOnly immediately
        await dbHelper.ReplaceUserRolesAsync(user.Id, RoleNames.Employee);
        var demotedRes = await SendAsync(client, HttpMethod.Get, "/_test/auth/admin", login.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, demotedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(demotedRes)).ErrorCode);

        // Employee endpoint still succeeds
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", login.AccessToken)).StatusCode);

        // Disable account in DB -> immediately rejected with 403 AUTH_ACCOUNT_DISABLED
        await dbHelper.SetUserActiveAsync(user.Id, false);
        var disabledRes = await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", login.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, disabledRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthAccountDisabled, (await ReadProblemAsync(disabledRes)).ErrorCode);

        // Re-enable and rotate SecurityStamp -> stale token rejected with 401 AUTH_TOKEN_REVOKED
        await dbHelper.SetUserActiveAsync(user.Id, true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var tracked = await um.FindByIdAsync(user.Id.ToString("D"));
            await um.UpdateSecurityStampAsync(tracked!);
        }

        var revokedRes = await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", login.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedRes.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(revokedRes)).ErrorCode);
    }

    [Fact]
    public async Task JwtValidation_DatabaseOutage_FailsClosedWith503()
    {
        await using var brokenFactory = new MasnadFoodApiFactory(
            connectionStringOverride: "Server=localhost;Database=MasnadFood_Unavailable_99999;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=1;");

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = "outage_user",
            FullName = "Outage User",
            Gender = Gender.Male,
            PhoneNumber = "777111222",
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        var token = brokenFactory.Services.GetRequiredService<IJwtTokenService>()
            .IssueAccessToken(user, [RoleNames.Employee])
            .AccessToken;

        using var client = brokenFactory.CreateClient();
        var res = await SendAsync(client, HttpMethod.Get, "/api/v1/auth/me", token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal(ApiErrorCodes.ServiceUnavailable, (await ReadProblemAsync(res)).ErrorCode);
    }

    // ==================== PASSWORD CHANGE TESTS ====================

    [Fact]
    public async Task ChangePassword_ValidationWrongCurrentWeakAndAtomicSuccess_WorkCorrectly()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var user = await dbHelper.CreateTestUserAsync("pw_flow", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Employee);

        using var client = factory.CreateClient();
        var initialLogin = await LoginViaApiAsync(client, user.UserName!, StrongPassword);
        var oldToken = initialLogin.AccessToken;

        // Incorrect current password -> 401 AUTH_INVALID_CURRENT_PASSWORD
        var wrongCur = await SendJsonAsync(
            client,
            "/api/v1/auth/change-password",
            new ChangePasswordRequestDto("WrongCurrent!1", AltStrongPassword, AltStrongPassword),
            oldToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongCur.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthInvalidCurrentPassword, (await ReadProblemAsync(wrongCur)).ErrorCode);

        // Confirmation mismatch -> 400 VALIDATION_ERROR
        var mismatch = await SendJsonAsync(
            client,
            "/api/v1/auth/change-password",
            new ChangePasswordRequestDto(StrongPassword, AltStrongPassword, "DifferentPass!99"),
            oldToken);
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(mismatch)).ErrorCode);

        // Weak password -> 400 AUTH_WEAK_PASSWORD
        var weak = await SendJsonAsync(
            client,
            "/api/v1/auth/change-password",
            new ChangePasswordRequestDto(StrongPassword, "weak", "weak"),
            oldToken);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthWeakPassword, (await ReadProblemAsync(weak)).ErrorCode);

        // Valid change succeeds, clears MustChangePassword, rotates SecurityStamp, and returns new JWT
        var okRes = await SendJsonAsync(
            client,
            "/api/v1/auth/change-password",
            new ChangePasswordRequestDto(StrongPassword, AltStrongPassword, AltStrongPassword),
            oldToken);
        Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
        var changed = await okRes.Content.ReadFromJsonAsync<LoginResponseDto>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(changed);
        Assert.False(changed.MustChangePassword);
        Assert.False(changed.User.MustChangePassword);

        // Old token revoked immediately
        var oldUse = await SendAsync(client, HttpMethod.Get, "/api/v1/auth/me", oldToken);
        Assert.Equal(HttpStatusCode.Unauthorized, oldUse.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(oldUse)).ErrorCode);

        // New token works for protected employee endpoints now
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/api/v1/auth/me", changed.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", changed.AccessToken)).StatusCode);

        // PasswordChanged audit exists
        var audits = await dbHelper.GetAuditLogsForEntityAsync(user.Id);
        Assert.Contains(audits, a => a.Action == "PasswordChanged" && a.ActorUserId == user.Id);
    }

    private sealed class FaultInjectingAuditInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not null &&
                eventData.Context.ChangeTracker.Entries<AuditLog>()
                    .Any(e => e.State == EntityState.Added && e.Entity.Action == "PasswordChanged"))
            {
                throw new InvalidOperationException("Simulated persistence failure during PasswordChanged audit write.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task ChangePassword_AtomicRollbackOnAuditFailure_PreservesOldPasswordAndFlags()
    {
        var faultInterceptor = new FaultInjectingAuditInterceptor();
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
        var user = await dbHelper.CreateTestUserAsync("pw_atomic", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Employee);
        var originalStamp = (await dbHelper.ReloadUserNoTrackingAsync(user.Id))!.SecurityStamp;

        using var client = factory.CreateClient();
        var login = await LoginViaApiAsync(client, user.UserName!, StrongPassword);

        var failRes = await SendJsonAsync(
            client,
            "/api/v1/auth/change-password",
            new ChangePasswordRequestDto(StrongPassword, AltStrongPassword, AltStrongPassword),
            login.AccessToken);
        Assert.Equal(HttpStatusCode.InternalServerError, failRes.StatusCode);

        // Verify complete rollback: MustChangePassword still true, SecurityStamp unchanged, old password still logs in, zero PasswordChanged logs
        var after = await dbHelper.ReloadUserNoTrackingAsync(user.Id);
        Assert.NotNull(after);
        Assert.True(after.MustChangePassword);
        Assert.Equal(originalStamp, after.SecurityStamp);

        var reloginWithOld = await LoginViaApiAsync(client, user.UserName!, StrongPassword);
        Assert.True(reloginWithOld.MustChangePassword);

        var audits = await dbHelper.GetAuditLogsForEntityAsync(user.Id);
        Assert.DoesNotContain(audits, a => a.Action == "PasswordChanged");
    }

    // ==================== AUTHORIZATION POLICY TESTS ====================

    [Fact]
    public async Task Authorization_PoliciesAndMustChangePasswordMatrix_EnforcedAccurately()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var tempEmp = await dbHelper.CreateTestUserAsync("pol_temp", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Employee);
        var activeEmp = await dbHelper.CreateTestUserAsync("pol_emp", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var activeAdmin = await dbHelper.CreateTestUserAsync("pol_adm", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Admin, RoleNames.Employee);

        using var client = factory.CreateClient();

        // Anonymous rejected across all protected & fallback endpoints
        string[] protectedPaths =
        [
            "/api/v1/auth/me",
            "/_test/auth/allow-password-change",
            "/_test/auth/active-user",
            "/_test/auth/employee",
            "/_test/auth/admin",
            "/_test/auth/fallback"
        ];

        foreach (var path in protectedPaths)
        {
            var res = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await ReadProblemAsync(res)).ErrorCode);
        }

        // MustChangePassword user: permitted ONLY on AllowPasswordChange routes
        var tempToken = (await LoginViaApiAsync(client, tempEmp.UserName!, StrongPassword)).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/api/v1/auth/me", tempToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/allow-password-change", tempToken)).StatusCode);

        foreach (var blockedPath in new[] { "/_test/auth/active-user", "/_test/auth/employee", "/_test/auth/admin", "/_test/auth/fallback" })
        {
            var blocked = await SendAsync(client, HttpMethod.Get, blockedPath, tempToken);
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
            Assert.Equal(ApiErrorCodes.AuthPasswordChangeRequired, (await ReadProblemAsync(blocked)).ErrorCode);
        }

        // Active Employee: accesses Employee, blocked from AdminOnly
        var empToken = (await LoginViaApiAsync(client, activeEmp.UserName!, StrongPassword)).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/active-user", empToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", empToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/fallback", empToken)).StatusCode);
        var empAdmin = await SendAsync(client, HttpMethod.Get, "/_test/auth/admin", empToken);
        Assert.Equal(HttpStatusCode.Forbidden, empAdmin.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthForbiddenRole, (await ReadProblemAsync(empAdmin)).ErrorCode);

        // Active Admin: accesses BOTH Employee and AdminOnly
        var admToken = (await LoginViaApiAsync(client, activeAdmin.UserName!, StrongPassword)).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", admToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/admin", admToken)).StatusCode);
    }

    // ==================== LOGOUT TESTS ====================

    [Fact]
    public async Task Logout_RevokesAllTokensForCallerAcrossSessions_WithoutAffectingOtherUsers()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var user1 = await dbHelper.CreateTestUserAsync("out_u1", StrongPassword, isActive: true, mustChangePassword: true, RoleNames.Employee);
        var user2 = await dbHelper.CreateTestUserAsync("out_u2", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        using var client = factory.CreateClient();
        var token1A = (await LoginViaApiAsync(client, user1.UserName!, StrongPassword)).AccessToken;
        var token1B = (await LoginViaApiAsync(client, user1.UserName!, StrongPassword)).AccessToken;
        var token2 = (await LoginViaApiAsync(client, user2.UserName!, StrongPassword)).AccessToken;

        // Logout succeeds even when MustChangePassword = true (AD-08)
        var logoutRes = await SendAsync(client, HttpMethod.Post, "/api/v1/auth/logout", token1A);
        Assert.Equal(HttpStatusCode.NoContent, logoutRes.StatusCode);

        // Both Token A and Token B for user1 are revoked everywhere
        foreach (var path in new[] { "/api/v1/auth/me", "/api/v1/auth/logout", "/_test/auth/allow-password-change" })
        {
            var rA = await SendAsync(client, path.EndsWith("logout") ? HttpMethod.Post : HttpMethod.Get, path, token1A);
            Assert.Equal(HttpStatusCode.Unauthorized, rA.StatusCode);
            Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(rA)).ErrorCode);
        }

        var rB = await SendAsync(client, HttpMethod.Get, "/api/v1/auth/me", token1B);
        Assert.Equal(HttpStatusCode.Unauthorized, rB.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthTokenRevoked, (await ReadProblemAsync(rB)).ErrorCode);

        // User2 remains completely valid
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", token2)).StatusCode);

        var audits = await dbHelper.GetAuditLogsForEntityAsync(user1.Id);
        Assert.Contains(audits, a => a.Action == "UserLoggedOut" && a.ActorUserId == user1.Id);
    }

    // ==================== SECURITY HARDENING TESTS ====================

    [Fact]
    public async Task Security_TokensResponsesAndRateLimitPartitioning_DoNotLeakSecretsOrAllowSpoofing()
    {
        await using var factory = new MasnadFoodApiFactory(
            rateLimitingEnabled: true,
            generalPermitLimit: 2,
            loginPermitLimit: 20);
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var u1 = await dbHelper.CreateTestUserAsync("sec_u1", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var u2 = await dbHelper.CreateTestUserAsync("sec_u2", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);

        var u1Db = await dbHelper.ReloadUserNoTrackingAsync(u1.Id);
        Assert.NotNull(u1Db);

        using var client = factory.CreateClient();
        var loginRes = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(u1.UserName!, StrongPassword),
            ContractJsonSerializerOptions.Default);
        var loginRaw = await loginRes.Content.ReadAsStringAsync();
        var loginDto = JsonSerializer.Deserialize<LoginResponseDto>(loginRaw, ContractJsonSerializerOptions.Default)!;
        var u2Token = (await LoginViaApiAsync(client, u2.UserName!, StrongPassword)).AccessToken;

        // 1. Auth responses do not expose Identity internals or secrets
        foreach (var forbiddenField in new[] { "passwordHash", "securityStamp", "concurrencyStamp", "accessFailedCount", "lockoutEnd", "phoneNumberConfirmed" })
        {
            Assert.DoesNotContain(forbiddenField, loginRaw, StringComparison.OrdinalIgnoreCase);
        }

        var meRes = await SendAsync(client, HttpMethod.Get, "/api/v1/auth/me", loginDto.AccessToken);
        var meRaw = await meRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("securityStamp", meRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passwordHash", meRaw, StringComparison.OrdinalIgnoreCase);

        // 2. JWT payload does not expose raw SecurityStamp, passwords, PII, or signing keys
        var jwtHandler = new JsonWebTokenHandler { MapInboundClaims = false };
        var parsedJwt = jwtHandler.ReadJsonWebToken(loginDto.AccessToken);
        var payloadJson = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parsedJwt.EncodedPayload));

        Assert.DoesNotContain(u1Db.SecurityStamp!, payloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(u1.Email!, payloadJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(u1.PhoneNumber!, payloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(u1.FullName, payloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(MasnadFoodApiFactory.TestSigningKey, payloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(MasnadFoodApiFactory.TestFingerprintKey, payloadJson, StringComparison.Ordinal);
        Assert.Contains($"\"{SecurityPolicies.TokenVersionClaimType}\"", payloadJson);

        // 3. Error responses do not disclose submitted credentials
        var badLoginRes = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(u1.UserName!, "SecretAttemptedPass!99"),
            ContractJsonSerializerOptions.Default);
        var badLoginRaw = await badLoginRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SecretAttemptedPass!99", badLoginRaw, StringComparison.Ordinal);

        // 4. Spoofed invalid JWT claiming u2's sub cannot touch u2's rate-limit bucket (falls back to IP bucket and gets 401)
        var spoofedJwt = BuildCustomJwt(
            factory.Time.GetUtcNow(),
            TimeSpan.FromMinutes(10),
            signingKeyRaw: "SpoofedKeyThatIsDefinitelyInvalid_1234567890!",
            sub: u2.Id.ToString("D"),
            tv: "fake");

        for (var i = 0; i < 3; i++)
        {
            var spoofRes = await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", spoofedJwt);
            Assert.True(spoofRes.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests);
        }

        // 5. u1 has 1 permit remaining (after /auth/me above consumed permit 1 of 2); exhausting u1 leaves u2 completely unthrottled on the same IP
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", loginDto.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", loginDto.AccessToken)).StatusCode);

        // u2 succeeds immediately (2/2 permits) on same client/IP because bucket is partitioned by validated UserId!
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", u2Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/_test/auth/employee", u2Token)).StatusCode);
    }

    [Fact]
    public async Task Security_TestOnlyEndpointsUnavailableInProduction_AndProductionEnforcesHttpsForAuth()
    {
        await using var prodFactory = new MasnadFoodApiFactory(
            environmentName: "Production",
            includeTestControllers: false,
            requireHttpsForSensitiveEndpoints: true);
        await using var dbHelper = new SqlServerAuthTestHelper(prodFactory.Services);
        var emp = await dbHelper.CreateTestUserAsync("prod_sec", StrongPassword, isActive: true, mustChangePassword: false, RoleNames.Employee);
        var token = prodFactory.Services.GetRequiredService<IJwtTokenService>()
            .IssueAccessToken(emp, [RoleNames.Employee])
            .AccessToken;

        using var client = prodFactory.CreateClient();

        // Health probe remains reachable
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/health/live")).StatusCode);

        // Plain HTTP POST login in Production with RequireHttpsForSensitiveEndpoints=true is rejected before credential processing (426)
        var httpLogin = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequestDto(emp.UserName!, StrongPassword),
            ContractJsonSerializerOptions.Default);
        Assert.Equal(HttpStatusCode.UpgradeRequired, httpLogin.StatusCode);

        // Over HTTPS base address, test-only diagnostic endpoint does NOT exist (404)
        using var httpsClient = prodFactory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        httpsClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NotFound, (await httpsClient.GetAsync("/_test/auth/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await httpsClient.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    // ==================== BOOTSTRAP TESTS ====================

    [Fact]
    public async Task Bootstrap_CreatesInitialAdminOnTestDb_EnforcesSecurityAndPreventsDuplicates()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        await dbHelper.VerifySafeTestDatabaseAsync();

        // Ensure no stray admins exist before running bootstrap test on MasnadFood_Test
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var existingAdmins = await um.GetUsersInRoleAsync(RoleNames.Admin);
            Assert.Empty(existingAdmins);
        }

        // Plaintext CLI password arguments must always be rejected
        Assert.Throws<ArgumentException>(() => InitialAdminBootstrapRunner.ParseArguments(
            ["--username", "boot_adm", "--full-name", "Boot Admin", "--phone", "777000111", "--gender", "Male", "--confirm-database", "MasnadFood_Test", "--password", StrongPassword]));

        // Run through real CLI runner using approved secret env var (never printed)
        const string envVar = "MASNADFOOD_TEST_BOOTSTRAP_SECRET";
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var bootUserName = $"boot_admin_{suffix}";
        Environment.SetEnvironmentVariable(envVar, StrongPassword);

        var outWriter = new StringWriter();
        var errWriter = new StringWriter();
        Guid createdAdminId = Guid.Empty;

        try
        {
            // Target database mismatch rejected
            var mismatchExit = await InitialAdminBootstrapRunner.RunAsync(
                ["bootstrap-admin", "--username", bootUserName, "--full-name", "Initial Admin", "--phone", "777000999", "--gender", "Male", "--confirm-database", "MasnadFood_Dev", "--password-env", envVar],
                factory.Services,
                outWriter,
                errWriter);
            Assert.Equal(1, mismatchExit);
            Assert.DoesNotContain(StrongPassword, outWriter.ToString());
            Assert.DoesNotContain(StrongPassword, errWriter.ToString());

            // Valid bootstrap against MasnadFood_Test succeeds
            var okOut = new StringWriter();
            var okErr = new StringWriter();
            var okExit = await InitialAdminBootstrapRunner.RunAsync(
                ["bootstrap-admin", "--username", bootUserName, "--full-name", "Initial Admin", "--phone", "777000999", "--gender", "Male", "--confirm-database", "MasnadFood_Test", "--password-env", envVar],
                factory.Services,
                okOut,
                okErr);

            Assert.Equal(0, okExit);
            var stdout = okOut.ToString();
            Assert.Contains(bootUserName, stdout);
            Assert.DoesNotContain(StrongPassword, stdout);

            await using var scope = factory.Services.CreateAsyncScope();
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var created = await um.FindByNameAsync(bootUserName);
            Assert.NotNull(created);
            createdAdminId = created.Id;
            dbHelper.TrackUser(createdAdminId);

            Assert.True(created.IsActive);
            Assert.True(created.MustChangePassword);
            var roles = await um.GetRolesAsync(created);
            Assert.Contains(RoleNames.Admin, roles);
            Assert.Contains(RoleNames.Employee, roles);

            var audits = await dbHelper.GetAuditLogsForEntityAsync(createdAdminId);
            var bootAudit = Assert.Single(audits, a => a.Action == "InitialAdministratorCreated");
            Assert.DoesNotContain(StrongPassword, bootAudit.NewValuesJson ?? string.Empty);

            // Second bootstrap attempt is rejected cleanly even with a different username
            var dupExit = await InitialAdminBootstrapRunner.RunAsync(
                ["bootstrap-admin", "--username", $"second_{suffix}", "--full-name", "Second Admin", "--phone", "777000888", "--gender", "Female", "--confirm-database", "MasnadFood_Test", "--password-env", envVar],
                factory.Services,
                new StringWriter(),
                new StringWriter());
            Assert.Equal(1, dupExit);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVar, null);
        }

        // Verify bootstrapped admin can login and is forced through MustChangePassword before AdminOnly
        using var client = factory.CreateClient();
        var bootLogin = await LoginViaApiAsync(client, bootUserName, StrongPassword);
        Assert.True(bootLogin.MustChangePassword);
        var adminBlocked = await SendAsync(client, HttpMethod.Get, "/_test/auth/admin", bootLogin.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, adminBlocked.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthPasswordChangeRequired, (await ReadProblemAsync(adminBlocked)).ErrorCode);
    }

    [Fact]
    public async Task SimplifiedPasswordPolicy_AllowsNumericOnlyAndRejectsArabicAcrossAllFlows()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var admin = await dbHelper.CreateTestUserAsync("adm_pwdpol", "7777777", true, false, RoleNames.Admin, RoleNames.Employee);
        using var client = factory.CreateClient();

        // Admin with 7-char repeated numeric-only password can authenticate
        var adminLogin = await LoginViaApiAsync(client, admin.UserName!, "7777777");
        Assert.False(string.IsNullOrWhiteSpace(adminLogin.AccessToken));

        // 1. Employee creation rejects Arabic-Indic digits, Arabic letters, and < 7 chars -> AUTH_WEAK_PASSWORD
        foreach (var badPwd in new[] { "123456", "كلمةمرور", "١٢٣٤٥٦٧" })
        {
            var badCreate = await SendJsonAsync(
                client,
                "/api/v1/employees",
                new MasnadFood.Core.Contracts.Employees.CreateEmployeeRequestDto(
                    "Policy Emp", $"emp_{Guid.NewGuid():N}"[..14], "777000111", null, Gender.Male, RoleNames.Employee, badPwd),
                adminLogin.AccessToken);
            Assert.Equal(HttpStatusCode.BadRequest, badCreate.StatusCode);
            Assert.Equal(ApiErrorCodes.AuthWeakPassword, (await ReadProblemAsync(badCreate)).ErrorCode);
        }

        // 2. Employee creation succeeds with numeric-only 7-digit password
        var empUserName = $"emp_{Guid.NewGuid():N}"[..14];
        var createOk = await SendJsonAsync(
            client,
            "/api/v1/employees",
            new MasnadFood.Core.Contracts.Employees.CreateEmployeeRequestDto(
                "Numeric Pwd Emp", empUserName, "777000111", null, Gender.Male, RoleNames.Employee, "1234567"),
            adminLogin.AccessToken);
        Assert.Equal(HttpStatusCode.Created, createOk.StatusCode);
        var createdEmp = await createOk.Content.ReadFromJsonAsync<MasnadFood.Core.Contracts.Employees.EmployeeDetailDto>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(createdEmp);

        // 3. Password reset rejects Arabic-Indic digits & succeeds with numeric-only 7-digit password
        var badReset = await SendJsonAsync(
            client,
            $"/api/v1/employees/{createdEmp.Id:D}/reset-password",
            new MasnadFood.Core.Contracts.Employees.ResetEmployeePasswordRequestDto("١٢٣٤٥٦٧"),
            adminLogin.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, badReset.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthWeakPassword, (await ReadProblemAsync(badReset)).ErrorCode);

        var okReset = await SendJsonAsync(
            client,
            $"/api/v1/employees/{createdEmp.Id:D}/reset-password",
            new MasnadFood.Core.Contracts.Employees.ResetEmployeePasswordRequestDto("7654321"),
            adminLogin.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, okReset.StatusCode);

        // 4. Employee logs in with reset password -> rejects Arabic password change -> accepts numeric-only change
        var empLogin = await LoginViaApiAsync(client, empUserName, "7654321");
        var badChange = await SendJsonAsync(
            client,
            "/api/v1/auth/change-password",
            new ChangePasswordRequestDto("7654321", "باسوورد1", "باسوورد1"),
            empLogin.AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, badChange.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthWeakPassword, (await ReadProblemAsync(badChange)).ErrorCode);

        var okChange = await SendJsonAsync(
            client,
            "/api/v1/auth/change-password",
            new ChangePasswordRequestDto("7654321", "1122334", "1122334"),
            empLogin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, okChange.StatusCode);

        // 5. Bootstrap enforces the same Arabic-character / length rules
        await using var scope = factory.Services.CreateAsyncScope();
        var bootstrapService = scope.ServiceProvider.GetRequiredService<MasnadFood.Api.Features.Auth.InitialAdminBootstrapService>();
        await Assert.ThrowsAsync<ArgumentException>(() => bootstrapService.CreateInitialAdminAsync(
            new MasnadFood.Api.Features.Auth.InitialAdminBootstrapRequest(
                "boot_bad", "Bad Boot", "777000111", Gender.Male, "١٢٣٤٥٦٧", "MasnadFood_Test")));
    }

    // ==================== HTTP HELPERS ====================

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string bearerToken)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> SendJsonAsync<T>(HttpClient client, string path, T body, string bearerToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body, options: ContractJsonSerializerOptions.Default)
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return await client.SendAsync(req);
    }

    private static Task<HttpResponseMessage> SendProtectedAsync(HttpClient client, string bearerToken) =>
        SendAsync(client, HttpMethod.Get, "/_test/auth/employee", bearerToken);

    private static async Task<ApiProblemDetails> SendProtectedAndReadProblemAsync(
        HttpClient client,
        string bearerToken,
        HttpStatusCode expectedStatus)
    {
        var res = await SendProtectedAsync(client, bearerToken);
        Assert.Equal(expectedStatus, res.StatusCode);
        return await ReadProblemAsync(res);
    }
}

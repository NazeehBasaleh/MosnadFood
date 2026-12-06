using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Core.Entities;
using JwtRegisteredClaimNames = Microsoft.IdentityModel.JsonWebTokens.JwtRegisteredClaimNames;

namespace MasnadFood.Api.Infrastructure.Security;

public sealed record IssuedAccessToken(
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    string TokenId);

public interface IJwtTokenService
{
    IssuedAccessToken IssueAccessToken(ApplicationUser user, IReadOnlyList<string> roles);
}

/// <summary>
/// Issues short-lived HS256 JWT bearer tokens containing minimal claims
/// (<c>sub</c>, <c>jti</c>, <c>iat</c>, <c>exp</c>, <c>role</c>, <c>tv</c>).
/// </summary>
public sealed class JwtTokenService(
    IOptions<JwtOptions> jwtOptions,
    ITokenVersionFingerprintService fingerprintService,
    TimeProvider timeProvider) : IJwtTokenService
{
    private readonly JwtOptions _options = jwtOptions.Value;
    private readonly SymmetricSecurityKey _signingKey = new(Encoding.UTF8.GetBytes(jwtOptions.Value.SigningKey));
    private readonly JsonWebTokenHandler _tokenHandler = new()
    {
        MapInboundClaims = false
    };

    public IssuedAccessToken IssueAccessToken(ApplicationUser user, IReadOnlyList<string> roles)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(roles);

        var now = timeProvider.GetUtcNow();
        var expiresAt = now.AddMinutes(_options.AccessTokenLifetimeMinutes);
        var jti = Guid.NewGuid().ToString("D");
        var fingerprint = fingerprintService.ComputeFingerprint(user.Id, user.SecurityStamp);

        var claims = new List<Claim>(4 + roles.Count)
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString("D")),
            new(JwtRegisteredClaimNames.Jti, jti),
            new(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
            new(SecurityPolicies.TokenVersionClaimType, fingerprint)
        };

        foreach (var role in roles.Distinct(StringComparer.Ordinal))
        {
            claims.Add(new Claim(SecurityPolicies.RoleClaimType, role));
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(claims, authenticationType: "Bearer", nameType: JwtRegisteredClaimNames.Sub, roleType: SecurityPolicies.RoleClaimType),
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.HmacSha256)
        };

        var token = _tokenHandler.CreateToken(descriptor);
        return new IssuedAccessToken(token, expiresAt, jti);
    }
}

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Infrastructure.Configuration;

namespace MasnadFood.Api.Infrastructure.Security;

public interface ITokenVersionFingerprintService
{
    string ComputeFingerprint(Guid userId, string? securityStamp);

    bool VerifyFingerprint(Guid userId, string? securityStamp, string? presentedFingerprint);
}

/// <summary>
/// Derives and verifies compact keyed HMAC-SHA256 token-version fingerprints (<c>tv</c> claim)
/// bound unambiguously to user identity and ASP.NET Core Identity <c>SecurityStamp</c>
/// without ever exposing raw <c>SecurityStamp</c> values in JWTs.
/// </summary>
public sealed class TokenVersionFingerprintService(IOptions<JwtOptions> jwtOptions)
    : ITokenVersionFingerprintService
{
    private readonly byte[] _keyBytes = Encoding.UTF8.GetBytes(jwtOptions.Value.TokenVersionFingerprintKey);

    public string ComputeFingerprint(Guid userId, string? securityStamp)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("User id cannot be empty.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(securityStamp))
        {
            throw new InvalidOperationException("SecurityStamp is required to compute a token fingerprint.");
        }

        var mac = ComputeMacBytes(userId, securityStamp);
        return Base64Url.EncodeToString(mac);
    }

    public bool VerifyFingerprint(Guid userId, string? securityStamp, string? presentedFingerprint)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(securityStamp) || string.IsNullOrWhiteSpace(presentedFingerprint))
        {
            return false;
        }

        byte[] presentedBytes;
        try
        {
            presentedBytes = Base64Url.DecodeFromChars(presentedFingerprint);
        }
        catch (FormatException)
        {
            return false;
        }

        var expectedBytes = ComputeMacBytes(userId, securityStamp);
        return presentedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes);
    }

    private byte[] ComputeMacBytes(Guid userId, string securityStamp)
    {
        // Fixed-width hyphenated Guid ('D') contains no ':' so userId and securityStamp cannot collide ambiguously.
        var payload = $"masnad-tv-v1:{userId:D}:{securityStamp}";
        return HMACSHA256.HashData(_keyBytes, Encoding.UTF8.GetBytes(payload));
    }
}

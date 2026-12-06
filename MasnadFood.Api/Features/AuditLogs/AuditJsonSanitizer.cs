using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Features.AuditLogs;

/// <summary>
/// Read-side defensive sanitizer for historical <c>AuditLogs</c> JSON payloads.
/// Normalizes property names (case, underscores, hyphens), scrubs nested objects/arrays,
/// fails closed on unexpected unparseable text, and redacts common embedded token patterns
/// without modifying underlying database rows. Arbitrary free-text secret detection is
/// inherently best-effort; allowlisted projection in <c>AuditWriter</c> remains primary.
/// </summary>
public static partial class AuditJsonSanitizer
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private const string UnparseablePlaceholder = "[UNPARSEABLE_AUDIT_PAYLOAD]";

    private static readonly string[] SensitivePropertySubstrings =
    [
        "password",
        "securitystamp",
        "accesstoken",
        "refreshtoken",
        "tokenhash",
        "signingkey",
        "clientsecret",
        "connectionstring",
        "apikey",
        "privatekey",
        "credential"
    ];

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\b")]
    private static partial Regex BearerJwtRegex();

    [GeneratedRegex(@"(?i)(password|pwd)\s*=\s*[^;\s""']+")]
    private static partial Regex InlineConnectionPasswordRegex();

    public static string? Sanitize(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return rawJson;
        }

        try
        {
            var root = JsonNode.Parse(rawJson);
            if (root is not JsonObject and not JsonArray)
            {
                return UnparseablePlaceholder;
            }

            if (!ScrubNode(root))
            {
                return rawJson;
            }

            return root.ToJsonString(ContractJsonSerializerOptions.Default);
        }
        catch (JsonException)
        {
            return UnparseablePlaceholder;
        }
    }

    private static bool ScrubNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
            {
                var modified = false;
                foreach (var key in obj.Select(kvp => kvp.Key).ToArray())
                {
                    if (IsSensitivePropertyName(key))
                    {
                        obj[key] = JsonValue.Create(RedactedPlaceholder);
                        modified = true;
                        continue;
                    }

                    if (ScrubNodeValue(obj, key))
                    {
                        modified = true;
                    }
                }

                return modified;
            }
            case JsonArray arr:
            {
                var modified = false;
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue elemVal && elemVal.TryGetValue<string>(out var elemStr))
                    {
                        var scrubbed = ScrubEmbeddedStringSecrets(elemStr, out var changed);
                        if (changed)
                        {
                            arr[i] = JsonValue.Create(scrubbed);
                            modified = true;
                        }
                    }
                    else if (ScrubNode(arr[i]))
                    {
                        modified = true;
                    }
                }

                return modified;
            }
            default:
                return false;
        }
    }

    private static bool ScrubNodeValue(JsonObject obj, string key)
    {
        if (obj[key] is JsonValue val && val.TryGetValue<string>(out var text))
        {
            var scrubbed = ScrubEmbeddedStringSecrets(text, out var changed);
            if (changed)
            {
                obj[key] = JsonValue.Create(scrubbed);
                return true;
            }
        }

        return ScrubNode(obj[key]);
    }

    private static string ScrubEmbeddedStringSecrets(string value, out bool changed)
    {
        var updated = BearerJwtRegex().Replace(value, "Bearer " + RedactedPlaceholder);
        updated = InlineConnectionPasswordRegex().Replace(updated, "$1=" + RedactedPlaceholder);
        changed = !string.Equals(updated, value, StringComparison.Ordinal);
        return updated;
    }

    private static bool IsSensitivePropertyName(string propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return false;
        }

        var normalized = propertyName
            .Trim()
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (string.Equals(normalized, "secret", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "jwt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "authorization", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "token", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var marker in SensitivePropertySubstrings)
        {
            if (normalized.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

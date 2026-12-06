using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using MasnadFood.Api.Infrastructure.Errors;

namespace MasnadFood.Api.Infrastructure.ExceptionHandling;

/// <summary>
/// Normalizes ASP.NET Core automatic [ApiController] model-validation failures into
/// sanitized ApiProblemDetails responses without leaking submitted secret values.
/// </summary>
public static class ValidationErrorResponseFactory
{
    private static readonly string[] SensitiveFieldHints =
    [
        "password",
        "token",
        "secret",
        "securitystamp",
        "signingkey",
        "connectionstring"
    ];

    public static IActionResult Create(ActionContext context)
    {
        var sanitizedErrors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in context.ModelState)
        {
            if (entry.Value.ValidationState != ModelValidationState.Invalid || entry.Value.Errors.Count == 0)
            {
                continue;
            }

            var cleanKey = NormalizeFieldKey(entry.Key);
            var isSensitiveField = SensitiveFieldHints.Any(h =>
                cleanKey.Contains(h, StringComparison.OrdinalIgnoreCase));

            var messages = entry.Value.Errors
                .Select(err => SanitizeMessage(err, cleanKey, isSensitiveField))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            sanitizedErrors[cleanKey] = messages;
        }

        var problem = ApiProblemDetailsFactory.Create(
            context.HttpContext,
            StatusCodes.Status400BadRequest,
            ApiErrorCodes.ValidationError,
            "Validation failed",
            "One or more input fields failed validation.",
            errors: sanitizedErrors);

        return new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = { "application/problem+json" }
        };
    }

    private static string NormalizeFieldKey(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return "request";
        }

        var key = rawKey.StartsWith("$.", StringComparison.Ordinal) ? rawKey[2..] : rawKey;
        if (key == "$")
        {
            return "request";
        }

        return key;
    }

    private static string SanitizeMessage(ModelError error, string cleanKey, bool isSensitiveField)
    {
        if (isSensitiveField)
        {
            return $"Invalid value supplied for '{cleanKey}'.";
        }

        if (string.IsNullOrWhiteSpace(error.ErrorMessage) ||
            error.ErrorMessage.Contains("JSON value could not be converted", StringComparison.OrdinalIgnoreCase) ||
            error.ErrorMessage.Contains("The JSON", StringComparison.OrdinalIgnoreCase) ||
            error.ErrorMessage.Contains("lineNumber", StringComparison.OrdinalIgnoreCase) ||
            error.ErrorMessage.Contains("Path: $", StringComparison.OrdinalIgnoreCase))
        {
            return $"Invalid value or format for '{cleanKey}'.";
        }

        return error.ErrorMessage;
    }
}

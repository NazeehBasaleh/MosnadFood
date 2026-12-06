using System.ComponentModel.DataAnnotations;

namespace MosnadFood.Web.Configuration;

/// <summary>
/// Strongly-typed configuration options for server-side HTTP communication between
/// <c>MosnadFood.Web</c> and <c>MasnadFood.Api</c>.
/// Contains no database connection strings or secrets.
/// </summary>
public sealed class ApiClientOptions : IValidatableObject
{
    public const string SectionName = "ApiClient";

    [Required(ErrorMessage = "ApiClient:BaseUrl is required.")]
    public string BaseUrl { get; set; } = string.Empty;

    [Range(5, 120, ErrorMessage = "ApiClient:TimeoutSeconds must be between 5 and 120 seconds.")]
    public int TimeoutSeconds { get; set; } = 30;

    [Range(10, 180, ErrorMessage = "ApiClient:PdfTimeoutSeconds must be between 10 and 180 seconds.")]
    public int PdfTimeoutSeconds { get; set; } = 90;

    /// <summary>
    /// Enables non-sensitive diagnostic hints in Development error models only.
    /// </summary>
    public bool IncludeDiagnosticDetailsInDevelopment { get; set; }

    public Uri GetNormalizedBaseUri()
    {
        var normalized = BaseUrl.Trim();
        if (!normalized.EndsWith('/'))
        {
            normalized += "/";
        }

        return new Uri(normalized, UriKind.Absolute);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            yield break;
        }

        if (!Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            yield return new ValidationResult(
                "ApiClient:BaseUrl must be a valid absolute http or https URL.",
                [nameof(BaseUrl)]);
            yield break;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            yield return new ValidationResult(
                "ApiClient:BaseUrl must not contain credentials, query strings, or URL fragments.",
                [nameof(BaseUrl)]);
        }

        if (uri.AbsolutePath.TrimEnd('/') != "/api/v1")
        {
            yield return new ValidationResult("ApiClient:BaseUrl must end in /api/v1/.", [nameof(BaseUrl)]);
        }
    }
}

using System.ComponentModel.DataAnnotations;

namespace MosnadFood.Web.Configuration;

public sealed class FrontendHostOptions : IValidatableObject
{
    public const string SectionName = "FrontendHost";

    [Required]
    public string PublicBaseUrl { get; set; } = string.Empty;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath != "/")
        {
            yield return new ValidationResult("FrontendHost:PublicBaseUrl must be an HTTPS origin without credentials.");
        }
    }
}

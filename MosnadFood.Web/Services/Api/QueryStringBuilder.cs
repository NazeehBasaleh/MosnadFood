using System.Globalization;
using System.Text;

namespace MosnadFood.Web.Services.Api;

/// <summary>
/// Builds deterministic query strings compatible with <c>MasnadFood.Api</c> contract binding
/// (<c>DateOnly</c> as <c>yyyy-MM-dd</c>, UTC <c>DateTimeOffset</c> as round-trip ISO-8601 <c>O</c>,
/// string enums, and invariant numeric values).
/// </summary>
public sealed class QueryStringBuilder
{
    private readonly List<KeyValuePair<string, string>> _parameters = [];

    public QueryStringBuilder Add(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!string.IsNullOrWhiteSpace(value))
        {
            _parameters.Add(new KeyValuePair<string, string>(name, value.Trim()));
        }

        return this;
    }

    public QueryStringBuilder Add(string name, int? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (value.HasValue)
        {
            _parameters.Add(new KeyValuePair<string, string>(name, value.Value.ToString(CultureInfo.InvariantCulture)));
        }

        return this;
    }

    public QueryStringBuilder Add(string name, bool? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (value.HasValue)
        {
            _parameters.Add(new KeyValuePair<string, string>(name, value.Value ? "true" : "false"));
        }

        return this;
    }

    public QueryStringBuilder Add(string name, Guid? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (value.HasValue && value.Value != Guid.Empty)
        {
            _parameters.Add(new KeyValuePair<string, string>(name, value.Value.ToString("D", CultureInfo.InvariantCulture)));
        }

        return this;
    }

    public QueryStringBuilder Add(string name, DateOnly? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (value.HasValue)
        {
            _parameters.Add(new KeyValuePair<string, string>(
                name,
                value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        return this;
    }

    public QueryStringBuilder Add(string name, DateTimeOffset? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (value.HasValue)
        {
            _parameters.Add(new KeyValuePair<string, string>(
                name,
                value.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
        }

        return this;
    }

    public QueryStringBuilder AddEnum<TEnum>(string name, TEnum? value)
        where TEnum : struct, Enum
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (value.HasValue)
        {
            _parameters.Add(new KeyValuePair<string, string>(name, value.Value.ToString()));
        }

        return this;
    }

    public string BuildUrl(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (_parameters.Count == 0)
        {
            return relativePath;
        }

        var separator = relativePath.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var sb = new StringBuilder(relativePath);
        for (var i = 0; i < _parameters.Count; i++)
        {
            sb.Append(i == 0 ? separator : '&');
            sb.Append(Uri.EscapeDataString(_parameters[i].Key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(_parameters[i].Value));
        }

        return sb.ToString();
    }
}

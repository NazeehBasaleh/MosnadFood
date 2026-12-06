using System.Text.Json;
using System.Text.Json.Serialization;

namespace MasnadFood.Core.Contracts.Common;

/// <summary>
/// Defines the shared <see cref="JsonSerializerOptions"/> conventions compatible with
/// both <c>MasnadFood.Api</c> and <c>MosnadFood.Web</c>.
/// </summary>
public static class ContractJsonSerializerOptions
{
    public static JsonSerializerOptions Default { get; } = CreateDefault();

    public static void Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        options.NumberHandling = JsonNumberHandling.Strict;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;

        for (var i = options.Converters.Count - 1; i >= 0; i--)
        {
            if (options.Converters[i] is JsonStringEnumConverter)
            {
                options.Converters.RemoveAt(i);
            }
        }

        // Strict string-only enum serialization and deserialization (rejects integers and undefined names).
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
    }

    public static JsonSerializerOptions CreateDefault()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(options);
        return options;
    }
}

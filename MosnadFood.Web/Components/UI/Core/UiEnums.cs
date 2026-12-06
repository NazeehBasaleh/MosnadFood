namespace MosnadFood.Web.Components.UI.Core;

public enum ButtonVariant
{
    Primary = 0,
    Secondary = 1,
    Soft = 2,
    Outline = 3,
    Ghost = 4,
    Danger = 5
}

public enum ComponentSize
{
    Sm = 0,
    Md = 1,
    Lg = 2
}

public enum BadgeVariant
{
    Primary = 0,
    Open = 1,
    Preparing = 2,
    Delivering = 3,
    Closed = 4,
    Neutral = 5,
    Promo = 6
}

public enum AlertVariant
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Danger = 3
}

public enum SkeletonVariant
{
    Text = 0,
    Heading = 1,
    Rect = 2,
    Circle = 3
}

public enum FieldOrientation
{
    Vertical = 0,
    Horizontal = 1
}

public enum SeparatorOrientation
{
    Horizontal = 0,
    Vertical = 1
}

internal static class ComponentCss
{
    public static string Combine(params string?[] classes)
    {
        return string.Join(' ', classes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()));
    }

    public static string SizeClass(string prefix, ComponentSize size) => size switch
    {
        ComponentSize.Sm => $"{prefix}--sm",
        ComponentSize.Lg => $"{prefix}--lg",
        _ => string.Empty
    };

    public static IReadOnlyDictionary<string, object>? WithoutClassAndReserved(
        IReadOnlyDictionary<string, object>? attributes,
        params string[] reservedNames)
    {
        if (attributes is null || attributes.Count == 0)
        {
            return null;
        }

        Dictionary<string, object>? filtered = null;
        foreach (var entry in attributes)
        {
            if (string.Equals(entry.Key, "class", StringComparison.OrdinalIgnoreCase) ||
                reservedNames.Any(r => string.Equals(r, entry.Key, StringComparison.OrdinalIgnoreCase)))
            {
                filtered ??= new Dictionary<string, object>(attributes, StringComparer.OrdinalIgnoreCase);
                filtered.Remove(entry.Key);
            }
        }

        return filtered ?? attributes;
    }

    public static string? ExtractClass(IReadOnlyDictionary<string, object>? attributes)
    {
        if (attributes is not null &&
            attributes.TryGetValue("class", out var value))
        {
            return value?.ToString();
        }

        return null;
    }
}

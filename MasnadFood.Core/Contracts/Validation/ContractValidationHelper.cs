using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Provides recursive DataAnnotations + <see cref="IValidatableObject"/> validation
/// and explicit UTC <see cref="DateTimeOffset"/> materialization helpers for shared contracts.
/// </summary>
public static class ContractValidationHelper
{
    /// <summary>
    /// Validates an object and its nested objects/collections recursively so standalone contract tests
    /// and non-MVC callers enforce the same rules as ASP.NET Core model validation.
    /// </summary>
    public static IReadOnlyList<ValidationResult> ValidateObjectGraph(object instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var results = new List<ValidationResult>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        ValidateRecursive(instance, string.Empty, results, visited);
        return results;
    }

    /// <summary>
    /// Restores explicit UTC semantics when converting SQL Server <c>datetime2</c> values known to hold UTC instants.
    /// Throws if passed a <see cref="DateTimeKind.Local"/> value to prevent silent timezone shifts.
    /// </summary>
    public static DateTimeOffset FromUtcDateTime(DateTime utcDateTime)
    {
        if (utcDateTime.Kind == DateTimeKind.Local)
        {
            throw new ArgumentException(
                "Local DateTime values cannot be reinterpreted as UTC timestamps without explicit conversion.",
                nameof(utcDateTime));
        }

        return new DateTimeOffset(DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc));
    }

    public static DateTimeOffset? FromNullableUtcDateTime(DateTime? utcDateTime) =>
        utcDateTime.HasValue ? FromUtcDateTime(utcDateTime.Value) : null;

    private static void ValidateRecursive(
        object instance,
        string prefix,
        List<ValidationResult> results,
        HashSet<object> visited)
    {
        if (!visited.Add(instance))
        {
            return;
        }

        var localResults = new List<ValidationResult>();
        Validator.TryValidateObject(instance, new ValidationContext(instance), localResults, validateAllProperties: true);

        // Validate primary constructor parameter attributes (used on positional record DTOs for ASP.NET Core MVC compatibility).
        var type = instance.GetType();
        foreach (var ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            var ctorParams = ctor.GetParameters();
            if (ctorParams.Length == 0)
            {
                continue;
            }

            foreach (var param in ctorParams)
            {
                if (string.IsNullOrEmpty(param.Name))
                {
                    continue;
                }

                var valAttrs = param.GetCustomAttributes<ValidationAttribute>(inherit: true).ToArray();
                if (valAttrs.Length == 0)
                {
                    continue;
                }

                var prop = type.GetProperty(param.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (prop is null || !prop.CanRead)
                {
                    continue;
                }

                var propValue = prop.GetValue(instance);
                var paramContext = new ValidationContext(instance)
                {
                    MemberName = prop.Name,
                    DisplayName = prop.Name
                };
                Validator.TryValidateValue(propValue, paramContext, localResults, valAttrs);
            }

            break;
        }

        foreach (var r in localResults)
        {
            var members = r.MemberNames.Any()
                ? r.MemberNames.Select(m => string.IsNullOrEmpty(prefix) ? m : $"{prefix}.{m}").ToArray()
                : string.IsNullOrEmpty(prefix) ? Array.Empty<string>() : [prefix];
            results.Add(new ValidationResult(r.ErrorMessage, members));
        }

        var properties = instance.GetType().GetProperties()
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0);

        foreach (var prop in properties)
        {
            if (prop.PropertyType == typeof(string) || prop.PropertyType.IsValueType)
            {
                continue;
            }

            var value = prop.GetValue(instance);
            if (value is null)
            {
                continue;
            }

            var propertyPrefix = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";

            if (value is IEnumerable enumerable)
            {
                var index = 0;
                foreach (var item in enumerable)
                {
                    if (item is not null && item is not string && !item.GetType().IsValueType)
                    {
                        ValidateRecursive(item, $"{propertyPrefix}[{index}]", results, visited);
                    }
                    index++;
                }
            }
            else
            {
                ValidateRecursive(value, propertyPrefix, results, visited);
            }
        }
    }
}

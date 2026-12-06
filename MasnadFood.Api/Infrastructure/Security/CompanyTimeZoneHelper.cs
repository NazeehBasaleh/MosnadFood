using MasnadFood.Core.Constants;

namespace MasnadFood.Api.Infrastructure.Security;

/// <summary>
/// Resolves the authoritative business date and time-of-day in <c>Asia/Aden</c> (<c>BR-37</c>)
/// from an injected <see cref="TimeProvider"/> without ever relying on server-local timezones.
/// </summary>
public static class CompanyTimeZoneHelper
{
    private static readonly Lazy<TimeZoneInfo> CompanyTimeZone = new(() => ResolveCompanyTimeZone(SystemDefaults.TimeZoneId));

    public static (DateOnly BusinessDate, TimeOnly LocalTime, DateTimeOffset LocalNow, DateTime UtcNow) GetAuthoritativeCompanyNow(
        TimeProvider timeProvider) =>
        GetAuthoritativeNow(timeProvider, SystemDefaults.TimeZoneId);

    public static (DateOnly BusinessDate, TimeOnly LocalTime, DateTimeOffset LocalNow, DateTime UtcNow) GetAuthoritativeNow(
        TimeProvider timeProvider,
        string timeZoneId)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        var tz = string.Equals(timeZoneId, SystemDefaults.TimeZoneId, StringComparison.Ordinal)
            ? CompanyTimeZone.Value
            : ResolveCompanyTimeZone(timeZoneId);

        var utcOffsetNow = timeProvider.GetUtcNow();
        var utcNow = utcOffsetNow.UtcDateTime;
        var localOffsetNow = TimeZoneInfo.ConvertTime(utcOffsetNow, tz);

        return (
            DateOnly.FromDateTime(localOffsetNow.DateTime),
            TimeOnly.FromDateTime(localOffsetNow.DateTime),
            localOffsetNow,
            utcNow);
    }

    public static TimeZoneInfo ResolveCompanyTimeZone(string timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            throw new InvalidOperationException("Company timezone identifier cannot be empty.");
        }

        if (!string.Equals(timeZoneId, SystemDefaults.TimeZoneId, StringComparison.Ordinal))
        {
            throw new NotSupportedException(
                $"Unsupported company timezone '{timeZoneId}'. Only '{SystemDefaults.TimeZoneId}' is supported.");
        }

        // Works natively on Linux and ICU-enabled Windows 10/11 (.NET 6+).
        if (TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var tz))
        {
            return tz;
        }

        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZoneId, out var windowsId)
            && TimeZoneInfo.TryFindSystemTimeZoneById(windowsId, out var windowsTz))
        {
            return windowsTz;
        }

        // Windows NLS fallback specifically for Asia/Aden (UTC+03:00 Arabia Standard Time).
        if (TimeZoneInfo.TryFindSystemTimeZoneById("Arab Standard Time", out var arabTz))
        {
            return arabTz;
        }

        throw new TimeZoneNotFoundException(
            $"The required company timezone '{timeZoneId}' could not be resolved on the host operating system.");
    }
}

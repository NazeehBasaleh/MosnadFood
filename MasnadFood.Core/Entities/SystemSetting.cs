using MasnadFood.Core.Constants;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Stores current configurable global system settings in a single fixed row (Id = 1).
/// Historical sessions copy snapshots independently and do not link by foreign key.
/// </summary>
public class SystemSetting
{
    public int Id { get; set; } = SystemDefaults.SystemSettingId;

    public string CompanyName { get; set; } = SystemDefaults.CompanyName;

    public string? RestaurantName { get; set; }

    public string? RestaurantPhone { get; set; }

    public decimal DailyBudget { get; set; } = SystemDefaults.DefaultDailyBudget;

    public decimal? AllowedBudgetExcess { get; set; }

    public TimeOnly? OpeningTime { get; set; }

    public TimeOnly ClosingTime { get; set; } = SystemDefaults.DefaultClosingTime;

    public string TimeZoneId { get; set; } = SystemDefaults.TimeZoneId;

    public string CurrencyCode { get; set; } = SystemDefaults.CurrencyCode;

    public DateTime UpdatedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];

    /// <summary>
    /// Calculated configuration completeness check; must be ignored in EF Core Fluent API (Step 07).
    /// </summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(RestaurantName)
        && DailyBudget > 0m
        && AllowedBudgetExcess is >= 0m
        && OpeningTime is not null
        && OpeningTime.Value < ClosingTime;
}

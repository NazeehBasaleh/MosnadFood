namespace MasnadFood.Core.Constants;

/// <summary>
/// Defines approved system default values for Mosnad Food configuration.
/// </summary>
public static class SystemDefaults
{
    /// <summary>
    /// Fixed primary key identifier for the single system settings row.
    /// </summary>
    public const int SystemSettingId = 1;

    /// <summary>
    /// Default company name.
    /// </summary>
    public const string CompanyName = "Mosnad";

    /// <summary>
    /// Default configurable daily meal allowance in YER.
    /// </summary>
    public const decimal DefaultDailyBudget = 5000m;

    /// <summary>
    /// Approved currency code.
    /// </summary>
    public const string CurrencyCode = "YER";

    /// <summary>
    /// Approved business timezone identifier (Yemen time).
    /// </summary>
    public const string TimeZoneId = "Asia/Aden";

    /// <summary>
    /// Default daily automatic order closing time (10:50 AM Yemen time).
    /// </summary>
    public static readonly TimeOnly DefaultClosingTime = new(10, 50);
}

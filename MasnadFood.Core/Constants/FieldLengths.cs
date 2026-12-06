namespace MasnadFood.Core.Constants;

/// <summary>
/// Centralizes approved maximum string lengths shared between Core validation and EF Core configurations.
/// </summary>
public static class FieldLengths
{
    public const int FullNameMaxLength = 200;
    public const int PhoneNumberMaxLength = 30;
    public const int CompanyNameMaxLength = 150;
    public const int RestaurantNameMaxLength = 200;
    public const int RestaurantPhoneMaxLength = 30;
    public const int TimeZoneIdMaxLength = 100;
    public const int CurrencyCodeMaxLength = 10;
    public const int FoodCategoryNameMaxLength = 150;
    public const int FoodItemNameMaxLength = 200;
    public const int FoodUnitMaxLength = 50;
    public const int ImagePathMaxLength = 260;
    public const int DecisionNoteMaxLength = 500;
    public const int PaymentNoteMaxLength = 500;
    public const int AuditActionMaxLength = 100;
    public const int AuditEntityTypeMaxLength = 100;
    public const int AuditEntityIdMaxLength = 64;
}

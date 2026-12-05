using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class SystemSettingConfiguration : IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> builder)
    {
        builder.ToTable("SystemSettings", t =>
        {
            t.HasCheckConstraint("CK_SystemSettings_SingleRow", "[Id] = 1");
            t.HasCheckConstraint("CK_SystemSettings_DailyBudget_Positive", "[DailyBudget] > 0");
            t.HasCheckConstraint(
                "CK_SystemSettings_AllowedBudgetExcess_NonNegative",
                "[AllowedBudgetExcess] IS NULL OR [AllowedBudgetExcess] >= 0");
            t.HasCheckConstraint(
                "CK_SystemSettings_OpeningBeforeClosing",
                "[OpeningTime] IS NULL OR [OpeningTime] < [ClosingTime]");
            t.HasCheckConstraint(
                "CK_SystemSettings_CurrencyCode",
                "[CurrencyCode] = N'YER'");
            t.HasCheckConstraint(
                "CK_SystemSettings_TimeZoneId",
                "[TimeZoneId] = N'Asia/Aden'");
            t.HasCheckConstraint(
                "CK_SystemSettings_RestaurantName_NotBlank",
                "[RestaurantName] IS NULL OR LEN(LTRIM(RTRIM([RestaurantName]))) > 0");
        });

        builder.HasKey(s => s.Id);

        builder.Property(s => s.Id)
            .ValueGeneratedNever();

        builder.Ignore(s => s.IsConfigured);

        builder.Property(s => s.CompanyName)
            .IsRequired()
            .HasMaxLength(FieldLengths.CompanyNameMaxLength)
            .HasDefaultValue(SystemDefaults.CompanyName)
            .ValueGeneratedNever();

        builder.Property(s => s.RestaurantName)
            .HasMaxLength(FieldLengths.RestaurantNameMaxLength);

        builder.Property(s => s.RestaurantPhone)
            .HasMaxLength(FieldLengths.RestaurantPhoneMaxLength);

        builder.Property(s => s.DailyBudget)
            .HasPrecision(18, 2)
            .HasDefaultValue(SystemDefaults.DefaultDailyBudget)
            .ValueGeneratedNever();

        builder.Property(s => s.AllowedBudgetExcess)
            .HasPrecision(18, 2);

        builder.Property(s => s.OpeningTime)
            .HasColumnType("time(0)");

        builder.Property(s => s.ClosingTime)
            .HasColumnType("time(0)")
            .HasDefaultValue(SystemDefaults.DefaultClosingTime)
            .ValueGeneratedNever();

        builder.Property(s => s.TimeZoneId)
            .IsRequired()
            .HasMaxLength(FieldLengths.TimeZoneIdMaxLength)
            .HasDefaultValue(SystemDefaults.TimeZoneId)
            .ValueGeneratedNever();

        builder.Property(s => s.CurrencyCode)
            .IsRequired()
            .HasMaxLength(FieldLengths.CurrencyCodeMaxLength)
            .HasDefaultValue(SystemDefaults.CurrencyCode)
            .ValueGeneratedNever();

        builder.Property(s => s.UpdatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(s => s.RowVersion)
            .IsRowVersion();
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;

namespace MasnadFood.EF.Configurations;

public sealed class DailySessionConfiguration : IEntityTypeConfiguration<DailySession>
{
    public void Configure(EntityTypeBuilder<DailySession> builder)
    {
        builder.ToTable("DailySessions", t =>
        {
            t.HasCheckConstraint("CK_DailySessions_BasicBudget_Positive", "[BasicBudget] > 0");
            t.HasCheckConstraint("CK_DailySessions_AllowedBudgetExcess_NonNegative", "[AllowedBudgetExcess] >= 0");
            t.HasCheckConstraint("CK_DailySessions_OpeningBeforeClosing", "[OpeningTime] < [ClosingTime]");
            t.HasCheckConstraint(
                "CK_DailySessions_DeliveryFee_NonNegative",
                "[DeliveryFee] IS NULL OR [DeliveryFee] >= 0");
            t.HasCheckConstraint("CK_DailySessions_Status", "[Status] IN (1, 2, 3, 4, 5)");
            t.HasCheckConstraint(
                "CK_DailySessions_RestaurantName_NotEmpty",
                "LEN(LTRIM(RTRIM([RestaurantName]))) > 0");
            t.HasCheckConstraint(
                "CK_DailySessions_ExportMetadataPair",
                "([ExportedAtUtc] IS NULL AND [ExportedByUserId] IS NULL) OR ([ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_DailySessions_CompleteMetadataPair",
                "([CompletedAtUtc] IS NULL AND [CompletedByUserId] IS NULL) OR ([CompletedAtUtc] IS NOT NULL AND [CompletedByUserId] IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_DailySessions_ExportedStatusMetadata",
                "[Status] NOT IN (4, 5) OR ([Status] = 4 AND [ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL) OR ([Status] = 5 AND (([ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL) OR ([ExportedAtUtc] IS NULL AND [ExportedByUserId] IS NULL AND [DeliveryFee] IS NOT NULL AND [DeliveryFee] = 0)))");
            t.HasCheckConstraint(
                "CK_DailySessions_CompletedRequiresDeliveryFee",
                "[Status] <> 5 OR ([DeliveryFee] IS NOT NULL AND [CompletedAtUtc] IS NOT NULL AND [CompletedByUserId] IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_DailySessions_OpenedClosedOrder",
                "[OpenedAtUtc] IS NULL OR [ClosedAtUtc] IS NULL OR [ClosedAtUtc] >= [OpenedAtUtc]");
        });

        builder.HasKey(s => s.Id);

        builder.Property(s => s.BusinessDate)
            .HasColumnType("date");

        builder.Property(s => s.Status)
            .HasConversion<int>()
            .HasDefaultValue(DailySessionStatus.Scheduled)
            .ValueGeneratedNever();

        builder.Property(s => s.BasicBudget)
            .HasPrecision(18, 2);

        builder.Property(s => s.AllowedBudgetExcess)
            .HasPrecision(18, 2);

        builder.Property(s => s.OpeningTime)
            .HasColumnType("time(0)");

        builder.Property(s => s.ClosingTime)
            .HasColumnType("time(0)");

        builder.Property(s => s.RestaurantName)
            .IsRequired()
            .HasMaxLength(FieldLengths.RestaurantNameMaxLength);

        builder.Property(s => s.DeliveryFee)
            .HasPrecision(18, 2);

        builder.Property(s => s.OpenedAtUtc)
            .HasColumnType("datetime2");

        builder.Property(s => s.ClosedAtUtc)
            .HasColumnType("datetime2");

        builder.Property(s => s.ExportedAtUtc)
            .HasColumnType("datetime2");

        builder.Property(s => s.CompletedAtUtc)
            .HasColumnType("datetime2");

        builder.Property(s => s.CreatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(s => s.UpdatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(s => s.RowVersion)
            .IsRowVersion();

        builder.HasOne(s => s.ExportedByUser)
            .WithMany()
            .HasForeignKey(s => s.ExportedByUserId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(s => s.CompletedByUser)
            .WithMany()
            .HasForeignKey(s => s.CompletedByUserId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(s => s.BusinessDate)
            .IsUnique()
            .HasDatabaseName("UX_DailySessions_BusinessDate");

        builder.HasIndex(s => s.ExportedByUserId)
            .HasDatabaseName("IX_DailySessions_ExportedByUserId");

        builder.HasIndex(s => s.CompletedByUserId)
            .HasDatabaseName("IX_DailySessions_CompletedByUserId");
    }
}

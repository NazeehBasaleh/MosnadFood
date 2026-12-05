using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;

namespace MasnadFood.EF.Configurations;

public sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("Orders", t =>
        {
            t.HasCheckConstraint("CK_Orders_OrderRevision_Positive", "[OrderRevision] >= 1");
            t.HasCheckConstraint("CK_Orders_Status", "[Status] IN (1, 2, 3, 4, 5)");
            t.HasCheckConstraint(
                "CK_Orders_StatusTimestamps",
                "([Status] = 1 AND [SubmittedAtUtc] IS NULL AND [CancelledAtUtc] IS NULL) OR ([Status] IN (2, 3, 4) AND [SubmittedAtUtc] IS NOT NULL AND [CancelledAtUtc] IS NULL) OR ([Status] = 5 AND [CancelledAtUtc] IS NOT NULL AND ([SubmittedAtUtc] IS NULL OR [CancelledAtUtc] >= [SubmittedAtUtc]))");
        });

        builder.HasKey(o => o.Id);

        builder.Ignore(o => o.OrderTotal);

        builder.Property(o => o.Status)
            .HasConversion<int>()
            .HasDefaultValue(OrderStatus.Draft)
            .ValueGeneratedNever();

        builder.Property(o => o.OrderRevision)
            .HasDefaultValue(1)
            .ValueGeneratedNever();

        builder.Property(o => o.SubmittedAtUtc)
            .HasColumnType("datetime2");

        builder.Property(o => o.CancelledAtUtc)
            .HasColumnType("datetime2");

        builder.Property(o => o.CreatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(o => o.UpdatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(o => o.RowVersion)
            .IsRowVersion();

        builder.HasOne(o => o.DailyParticipant)
            .WithOne(p => p.Order)
            .HasForeignKey<Order>(o => o.DailyParticipantId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(o => o.DailyParticipantId)
            .IsUnique()
            .HasDatabaseName("UX_Orders_DailyParticipantId");

        builder.HasIndex(o => o.Status)
            .HasDatabaseName("IX_Orders_Status");
    }
}

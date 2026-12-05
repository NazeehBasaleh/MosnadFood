using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        builder.ToTable("OrderItems", t =>
        {
            t.HasCheckConstraint("CK_OrderItems_Quantity_Positive", "[Quantity] > 0");
            t.HasCheckConstraint("CK_OrderItems_UnitPrice_Positive", "[UnitPriceSnapshot] > 0");
            t.HasCheckConstraint(
                "CK_OrderItems_Name_NotEmpty",
                "LEN(LTRIM(RTRIM([FoodItemNameSnapshot]))) > 0");
            t.HasCheckConstraint(
                "CK_OrderItems_Unit_NotEmpty",
                "LEN(LTRIM(RTRIM([UnitSnapshot]))) > 0");
        });

        builder.HasKey(oi => oi.Id);

        builder.Ignore(oi => oi.LineTotal);

        builder.Property(oi => oi.FoodItemNameSnapshot)
            .IsRequired()
            .HasMaxLength(FieldLengths.FoodItemNameMaxLength);

        builder.Property(oi => oi.UnitSnapshot)
            .IsRequired()
            .HasMaxLength(FieldLengths.FoodUnitMaxLength);

        builder.Property(oi => oi.UnitPriceSnapshot)
            .HasPrecision(18, 2);

        builder.Property(oi => oi.CreatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(oi => oi.UpdatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(oi => oi.Order)
            .WithMany(o => o.Items)
            .HasForeignKey(oi => oi.OrderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(oi => oi.FoodItem)
            .WithMany()
            .HasForeignKey(oi => oi.FoodItemId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(oi => new { oi.OrderId, oi.FoodItemId })
            .IsUnique()
            .HasDatabaseName("UX_OrderItems_OrderId_FoodItemId");

        builder.HasIndex(oi => oi.FoodItemId)
            .HasDatabaseName("IX_OrderItems_FoodItemId");
    }
}

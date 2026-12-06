using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class FoodItemConfiguration : IEntityTypeConfiguration<FoodItem>
{
    public void Configure(EntityTypeBuilder<FoodItem> builder)
    {
        builder.ToTable("FoodItems", t =>
        {
            t.HasCheckConstraint("CK_FoodItems_Price_Positive", "[Price] > 0");
            t.HasCheckConstraint("CK_FoodItems_Name_NotEmpty", "LEN(LTRIM(RTRIM([Name]))) > 0");
            t.HasCheckConstraint("CK_FoodItems_Unit_NotEmpty", "LEN(LTRIM(RTRIM([Unit]))) > 0");
            t.HasCheckConstraint(
                "CK_FoodItems_ArchivedNotAvailable",
                "[IsArchived] = 0 OR [IsAvailable] = 0");
        });

        builder.HasKey(i => i.Id);

        builder.Property(i => i.Name)
            .IsRequired()
            .HasMaxLength(FieldLengths.FoodItemNameMaxLength);

        builder.Property(i => i.Unit)
            .IsRequired()
            .HasMaxLength(FieldLengths.FoodUnitMaxLength);

        builder.Property(i => i.Price)
            .HasPrecision(18, 2);

        builder.Property(i => i.IsAvailable)
            .HasDefaultValue(true)
            .ValueGeneratedNever();

        builder.Property(i => i.IsArchived)
            .HasDefaultValue(false)
            .ValueGeneratedNever();

        builder.Property(i => i.ImagePath)
            .HasMaxLength(FieldLengths.ImagePathMaxLength)
            .IsRequired(false);

        builder.Property(i => i.CreatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(i => i.UpdatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(i => i.RowVersion)
            .IsRowVersion();

        builder.HasOne(i => i.Category)
            .WithMany(c => c.FoodItems)
            .HasForeignKey(i => i.FoodCategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(i => i.FoodCategoryId)
            .HasDatabaseName("IX_FoodItems_FoodCategoryId");
    }
}

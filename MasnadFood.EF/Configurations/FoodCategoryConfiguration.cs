using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class FoodCategoryConfiguration : IEntityTypeConfiguration<FoodCategory>
{
    public void Configure(EntityTypeBuilder<FoodCategory> builder)
    {
        builder.ToTable("FoodCategories", t =>
        {
            t.HasCheckConstraint(
                "CK_FoodCategories_Name_NotEmpty",
                "LEN(LTRIM(RTRIM([Name]))) > 0");
        });

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Name)
            .IsRequired()
            .HasMaxLength(FieldLengths.FoodCategoryNameMaxLength);

        builder.Property(c => c.IsActive)
            .HasDefaultValue(true)
            .ValueGeneratedNever();

        builder.Property(c => c.ImagePath)
            .HasMaxLength(FieldLengths.ImagePathMaxLength)
            .IsRequired(false);

        builder.Property(c => c.CreatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(c => c.UpdatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.ToTable("AspNetUsers", t =>
        {
            t.HasCheckConstraint(
                "CK_AspNetUsers_Gender",
                "[Gender] IN (1, 2)");
            t.HasCheckConstraint(
                "CK_AspNetUsers_FullName_NotEmpty",
                "LEN(LTRIM(RTRIM([FullName]))) > 0");
            t.HasCheckConstraint(
                "CK_AspNetUsers_UserName_NotEmpty",
                "[UserName] IS NOT NULL AND LEN(LTRIM(RTRIM([UserName]))) > 0");
            t.HasCheckConstraint(
                "CK_AspNetUsers_PhoneNumber_NotEmpty",
                "[PhoneNumber] IS NOT NULL AND LEN(LTRIM(RTRIM([PhoneNumber]))) > 0");
        });

        builder.Property(u => u.FullName)
            .IsRequired()
            .HasMaxLength(FieldLengths.FullNameMaxLength);

        builder.Property(u => u.Gender)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(u => u.UserName)
            .IsRequired();

        builder.Property(u => u.PhoneNumber)
            .IsRequired()
            .HasMaxLength(FieldLengths.PhoneNumberMaxLength);

        builder.Property(u => u.IsActive)
            .HasDefaultValue(true)
            .ValueGeneratedNever();

        builder.Property(u => u.MustChangePassword)
            .HasDefaultValue(true)
            .ValueGeneratedNever();

        builder.Property(u => u.CreatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.Property(u => u.UpdatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");
    }
}

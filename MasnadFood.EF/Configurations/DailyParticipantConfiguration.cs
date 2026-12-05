using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class DailyParticipantConfiguration : IEntityTypeConfiguration<DailyParticipant>
{
    public void Configure(EntityTypeBuilder<DailyParticipant> builder)
    {
        builder.ToTable("DailyParticipants", t =>
        {
            t.HasCheckConstraint(
                "CK_DailyParticipants_FullName_NotEmpty",
                "LEN(LTRIM(RTRIM([EmployeeFullNameSnapshot]))) > 0");
        });

        builder.HasKey(p => p.Id);

        builder.Property(p => p.EmployeeFullNameSnapshot)
            .IsRequired()
            .HasMaxLength(FieldLengths.FullNameMaxLength);

        builder.Property(p => p.CreatedAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(p => p.DailySession)
            .WithMany(s => s.Participants)
            .HasForeignKey(p => p.DailySessionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.User)
            .WithMany(u => u.DailyParticipants)
            .HasForeignKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.DailySessionId, p.UserId })
            .IsUnique()
            .HasDatabaseName("UX_DailyParticipants_DailySessionId_UserId");

        builder.HasIndex(p => p.UserId)
            .HasDatabaseName("IX_DailyParticipants_UserId");
    }
}

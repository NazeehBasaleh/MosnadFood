using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("AuditLogs", t =>
        {
            t.HasCheckConstraint("CK_AuditLogs_ActorType", "[ActorType] IN (1, 2)");
            t.HasCheckConstraint(
                "CK_AuditLogs_ActorConsistency",
                "([ActorType] = 1 AND [ActorUserId] IS NOT NULL) OR ([ActorType] = 2 AND [ActorUserId] IS NULL)");
            t.HasCheckConstraint("CK_AuditLogs_Action_NotEmpty", "LEN(LTRIM(RTRIM([Action]))) > 0");
            t.HasCheckConstraint("CK_AuditLogs_EntityType_NotEmpty", "LEN(LTRIM(RTRIM([EntityType]))) > 0");
            t.HasCheckConstraint("CK_AuditLogs_EntityId_NotEmpty", "LEN(LTRIM(RTRIM([EntityId]))) > 0");
            t.HasCheckConstraint(
                "CK_AuditLogs_OldValuesJson_Valid",
                "[OldValuesJson] IS NULL OR ISJSON([OldValuesJson]) = 1");
            t.HasCheckConstraint(
                "CK_AuditLogs_NewValuesJson_Valid",
                "[NewValuesJson] IS NULL OR ISJSON([NewValuesJson]) = 1");
        });

        builder.HasKey(a => a.Id);

        builder.Property(a => a.ActorType)
            .HasConversion<int>();

        builder.Property(a => a.Action)
            .IsRequired()
            .HasMaxLength(FieldLengths.AuditActionMaxLength);

        builder.Property(a => a.EntityType)
            .IsRequired()
            .HasMaxLength(FieldLengths.AuditEntityTypeMaxLength);

        builder.Property(a => a.EntityId)
            .IsRequired()
            .HasMaxLength(FieldLengths.AuditEntityIdMaxLength);

        builder.Property(a => a.OldValuesJson)
            .HasColumnType("nvarchar(max)");

        builder.Property(a => a.NewValuesJson)
            .HasColumnType("nvarchar(max)");

        builder.Property(a => a.OccurredAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(a => a.ActorUser)
            .WithMany()
            .HasForeignKey(a => a.ActorUserId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(a => new { a.ActorUserId, a.OccurredAtUtc })
            .HasDatabaseName("IX_AuditLogs_ActorUserId_OccurredAtUtc");

        builder.HasIndex(a => new { a.EntityType, a.EntityId, a.OccurredAtUtc })
            .HasDatabaseName("IX_AuditLogs_EntityType_EntityId_OccurredAtUtc");

        builder.HasIndex(a => a.OccurredAtUtc)
            .HasDatabaseName("IX_AuditLogs_OccurredAtUtc");
    }
}

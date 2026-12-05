using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class OrderApprovalConfiguration : IEntityTypeConfiguration<OrderApproval>
{
    public void Configure(EntityTypeBuilder<OrderApproval> builder)
    {
        builder.ToTable("OrderApprovals", t =>
        {
            t.HasCheckConstraint("CK_OrderApprovals_OrderRevision_Positive", "[OrderRevision] >= 1");
            t.HasCheckConstraint("CK_OrderApprovals_OrderTotal_Positive", "[OrderTotalSnapshot] > 0");
            t.HasCheckConstraint("CK_OrderApprovals_ExcessAmount_Positive", "[ExcessAmountSnapshot] > 0");
            t.HasCheckConstraint(
                "CK_OrderApprovals_ExcessLessThanTotal",
                "[ExcessAmountSnapshot] < [OrderTotalSnapshot]");
            t.HasCheckConstraint("CK_OrderApprovals_Decision", "[Decision] IN (1, 2)");
        });

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Decision)
            .HasConversion<int>();

        builder.Property(a => a.DecisionNote)
            .HasMaxLength(FieldLengths.DecisionNoteMaxLength);

        builder.Property(a => a.OrderTotalSnapshot)
            .HasPrecision(18, 2);

        builder.Property(a => a.ExcessAmountSnapshot)
            .HasPrecision(18, 2);

        builder.Property(a => a.DecisionAtUtc)
            .HasColumnType("datetime2")
            .HasDefaultValueSql("SYSUTCDATETIME()");

        builder.HasOne(a => a.Order)
            .WithMany(o => o.Approvals)
            .HasForeignKey(a => a.OrderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(a => a.ReviewedByUser)
            .WithMany()
            .HasForeignKey(a => a.ReviewedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(a => new { a.OrderId, a.OrderRevision })
            .IsUnique()
            .HasDatabaseName("UX_OrderApprovals_OrderId_OrderRevision");

        builder.HasIndex(a => new { a.ReviewedByUserId, a.DecisionAtUtc })
            .HasDatabaseName("IX_OrderApprovals_ReviewedByUserId_DecisionAtUtc");

        builder.HasIndex(a => a.DecisionAtUtc)
            .HasDatabaseName("IX_OrderApprovals_DecisionAtUtc");
    }
}

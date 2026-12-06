using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class OrderPaymentConfiguration : IEntityTypeConfiguration<OrderPayment>
{
    public void Configure(EntityTypeBuilder<OrderPayment> builder)
    {
        builder.ToTable("OrderPayments", t =>
        {
            t.HasCheckConstraint("CK_OrderPayments_Amount_Positive", "[Amount] > 0");
            t.HasCheckConstraint("CK_OrderPayments_OrderRevision_Positive", "[OrderRevision] >= 1");
            t.HasCheckConstraint("CK_OrderPayments_TransactionType_Valid", "[TransactionType] IN (1, 2)");
            t.HasCheckConstraint(
                "CK_OrderPayments_TransactionType_ReversedPayment",
                "([TransactionType] = 1 AND [ReversedPaymentId] IS NULL) OR ([TransactionType] = 2 AND [ReversedPaymentId] IS NOT NULL)");
            t.HasCheckConstraint(
                "CK_OrderPayments_SelfReference_NotEqual",
                "[ReversedPaymentId] IS NULL OR [ReversedPaymentId] <> [Id]");
            t.HasCheckConstraint(
                "CK_OrderPayments_OperationId_NotEmpty",
                "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
            t.HasCheckConstraint(
                "CK_OrderPayments_ReversalReason_Required",
                "[TransactionType] = 1 OR ([Note] IS NOT NULL AND LEN(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(REPLACE([Note], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''), NCHAR(160), N'')))) > 0)");
        });

        builder.HasKey(p => p.Id);

        builder.Property(p => p.OperationId)
            .IsRequired();

        builder.Property(p => p.OrderId)
            .IsRequired();

        builder.Property(p => p.OrderRevision)
            .IsRequired();

        builder.Property(p => p.Amount)
            .HasPrecision(18, 2)
            .IsRequired();

        builder.Property(p => p.TransactionType)
            .HasConversion<int>()
            .IsRequired();

        builder.Property(p => p.ReversedPaymentId)
            .IsRequired(false);

        builder.Property(p => p.PerformedByUserId)
            .IsRequired();

        builder.Property(p => p.OccurredAtUtc)
            .HasColumnType("datetime2")
            .IsRequired();

        builder.Property(p => p.Note)
            .HasMaxLength(FieldLengths.PaymentNoteMaxLength)
            .IsRequired(false);

        builder.HasOne(p => p.Order)
            .WithMany(o => o.Payments)
            .HasForeignKey(p => p.OrderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.PerformedByUser)
            .WithMany()
            .HasForeignKey(p => p.PerformedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.ReversedPayment)
            .WithOne()
            .HasForeignKey<OrderPayment>(p => p.ReversedPaymentId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(p => p.OperationId)
            .IsUnique()
            .HasDatabaseName("UX_OrderPayments_OperationId");

        builder.HasIndex(p => p.ReversedPaymentId)
            .IsUnique()
            .HasFilter("[ReversedPaymentId] IS NOT NULL")
            .HasDatabaseName("UX_OrderPayments_ReversedPaymentId");

        builder.HasIndex(p => new { p.OrderId, p.OrderRevision, p.OccurredAtUtc })
            .HasDatabaseName("IX_OrderPayments_OrderId_OrderRevision_OccurredAtUtc");

        builder.HasIndex(p => new { p.PerformedByUserId, p.OccurredAtUtc })
            .HasDatabaseName("IX_OrderPayments_PerformedByUserId_OccurredAtUtc");
    }
}

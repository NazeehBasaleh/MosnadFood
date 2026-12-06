using MasnadFood.Core.Common;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Represents an employee's single lunch order within a daily session.
/// </summary>
public class Order : IAuditableEntity
{
    public int Id { get; set; }

    public int DailyParticipantId { get; set; }

    public OrderStatus Status { get; set; } = OrderStatus.Draft;

    public int OrderRevision { get; set; } = 1;

    public DateTime? SubmittedAtUtc { get; set; }

    public DateTime? CancelledAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public DailyParticipant DailyParticipant { get; set; } = null!;

    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();

    public ICollection<OrderApproval> Approvals { get; set; } = new List<OrderApproval>();

    public ICollection<OrderPayment> Payments { get; set; } = new List<OrderPayment>();

    /// <summary>
    /// Calculated total of currently loaded <see cref="Items"/>.
    /// Valid ONLY when the complete <see cref="Items"/> collection has been loaded;
    /// future database reports must calculate totals using SQL-translatable projections.
    /// Must be ignored in EF Core Fluent API (Step 07).
    /// </summary>
    public decimal OrderTotal => Items.Sum(item => item.LineTotal);
}

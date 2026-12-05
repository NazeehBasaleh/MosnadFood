using MasnadFood.Core.Common;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Represents a single menu item line within an order, preserving historical name, unit, and unit price snapshots.
/// </summary>
public class OrderItem : IAuditableEntity
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public int FoodItemId { get; set; }

    public required string FoodItemNameSnapshot { get; set; }

    public required string UnitSnapshot { get; set; }

    public required decimal UnitPriceSnapshot { get; set; }

    public required int Quantity { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public Order Order { get; set; } = null!;

    public FoodItem FoodItem { get; set; } = null!;

    /// <summary>
    /// Calculated line subtotal (<see cref="Quantity"/> * <see cref="UnitPriceSnapshot"/>).
    /// Must be ignored in EF Core Fluent API (Step 07).
    /// </summary>
    public decimal LineTotal => Quantity * UnitPriceSnapshot;
}

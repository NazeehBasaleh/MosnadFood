using MasnadFood.Core.Common;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Represents a food item in the fixed restaurant menu.
/// Historical items are archived rather than physically deleted.
/// </summary>
public class FoodItem : IAuditableEntity
{
    public int Id { get; set; }

    public int FoodCategoryId { get; set; }

    public required string Name { get; set; }

    public required string Unit { get; set; }

    public required decimal Price { get; set; }

    public bool IsAvailable { get; set; } = true;

    public bool IsArchived { get; set; } = false;

    public string? ImagePath { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public FoodCategory Category { get; set; } = null!;
}

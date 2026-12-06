using MasnadFood.Core.Common;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Organizes menu items for the fixed restaurant.
/// </summary>
public class FoodCategory : IAuditableEntity
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public bool IsActive { get; set; } = true;

    public string? ImagePath { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public ICollection<FoodItem> FoodItems { get; set; } = new List<FoodItem>();
}

namespace MasnadFood.Core.Common;

/// <summary>
/// Marks entities that record a UTC creation timestamp managed by persistence interceptors.
/// </summary>
public interface ICreatableEntity
{
    /// <summary>
    /// Gets or sets the UTC timestamp when the record was created.
    /// </summary>
    DateTime CreatedAtUtc { get; set; }
}

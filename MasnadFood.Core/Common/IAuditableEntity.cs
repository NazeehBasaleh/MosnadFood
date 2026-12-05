namespace MasnadFood.Core.Common;

/// <summary>
/// Marks mutable entities that track both UTC creation and last-modification timestamps.
/// </summary>
public interface IAuditableEntity : ICreatableEntity
{
    /// <summary>
    /// Gets or sets the UTC timestamp when the record was last modified.
    /// </summary>
    DateTime UpdatedAtUtc { get; set; }
}

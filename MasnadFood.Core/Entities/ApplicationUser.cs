using Microsoft.AspNetCore.Identity;
using MasnadFood.Core.Common;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Represents an employee or administrator account managed via ASP.NET Core Identity.
/// </summary>
public class ApplicationUser : IdentityUser<Guid>, IAuditableEntity
{
    public required string FullName { get; set; }

    public required Gender Gender { get; set; }

    public bool IsActive { get; set; } = true;

    public bool MustChangePassword { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public ICollection<DailyParticipant> DailyParticipants { get; set; } = new List<DailyParticipant>();
}

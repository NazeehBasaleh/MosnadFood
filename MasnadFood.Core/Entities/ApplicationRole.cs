using Microsoft.AspNetCore.Identity;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Represents an ASP.NET Core Identity authorization role.
/// </summary>
public class ApplicationRole : IdentityRole<Guid>
{
    public ApplicationRole()
    {
    }

    public ApplicationRole(string roleName) : base(roleName)
    {
    }
}

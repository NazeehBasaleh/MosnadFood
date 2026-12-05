using Microsoft.AspNetCore.Identity;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Seed;

/// <summary>
/// Idempotently seeds required ASP.NET Core Identity roles (<see cref="RoleNames.Admin"/> and <see cref="RoleNames.Employee"/>).
/// Requires ASP.NET Core Identity role services (<c>RoleManager&lt;ApplicationRole&gt;</c>) to be registered by the host application.
/// </summary>
public sealed class RoleSeeder
{
    private static readonly string[] RequiredRoles =
    [
        RoleNames.Admin,
        RoleNames.Employee
    ];

    private readonly RoleManager<ApplicationRole> _roleManager;

    public RoleSeeder(RoleManager<ApplicationRole> roleManager)
    {
        _roleManager = roleManager ?? throw new ArgumentNullException(nameof(roleManager));
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var roleName in RequiredRoles)
        {
            if (await _roleManager.RoleExistsAsync(roleName))
            {
                continue;
            }

            var result = await _roleManager.CreateAsync(new ApplicationRole(roleName));
            if (!result.Succeeded)
            {
                var errors = string.Join("; ", result.Errors.Select(e => $"{e.Code}: {e.Description}"));
                throw new InvalidOperationException($"Failed to seed role '{roleName}': {errors}");
            }
        }
    }
}

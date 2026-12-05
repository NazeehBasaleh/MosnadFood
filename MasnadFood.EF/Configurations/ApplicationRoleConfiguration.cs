using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Configurations;

public sealed class ApplicationRoleConfiguration : IEntityTypeConfiguration<ApplicationRole>
{
    public void Configure(EntityTypeBuilder<ApplicationRole> builder)
    {
        // Preserves standard ASP.NET Core Identity table and RoleNameIndex.
        builder.ToTable("AspNetRoles");
    }
}

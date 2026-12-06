using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Data;

/// <summary>
/// Entity Framework Core database context for Mosnad Food, integrating ASP.NET Core Identity
/// and the business domain entities.
/// </summary>
public class ApplicationDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    public DbSet<FoodCategory> FoodCategories => Set<FoodCategory>();

    public DbSet<FoodItem> FoodItems => Set<FoodItem>();

    public DbSet<DailySession> DailySessions => Set<DailySession>();

    public DbSet<DailyParticipant> DailyParticipants => Set<DailyParticipant>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderItem> OrderItems => Set<OrderItem>();

    public DbSet<OrderApproval> OrderApprovals => Set<OrderApproval>();

    public DbSet<OrderPayment> OrderPayments => Set<OrderPayment>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}

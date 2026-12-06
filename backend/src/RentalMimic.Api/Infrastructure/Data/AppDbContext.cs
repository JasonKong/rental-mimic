using Microsoft.EntityFrameworkCore;

namespace RentalMimic.Api.Infrastructure.Data;

/// <summary>
/// The one DbContext of the application. Each module configures its own entities with
/// <see cref="IEntityTypeConfiguration{TEntity}"/> classes in its folder.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}

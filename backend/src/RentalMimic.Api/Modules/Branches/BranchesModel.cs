using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.Api.Modules.Branches;

internal static class BranchesDb
{
    public static DbSet<Region> Regions(this AppDbContext db) => db.Set<Region>();

    public static DbSet<Branch> Branches(this AppDbContext db) => db.Set<Branch>();

    public static DbSet<BranchOpeningHours> OpeningHours(this AppDbContext db) => db.Set<BranchOpeningHours>();

    public static DbSet<BranchClosure> Closures(this AppDbContext db) => db.Set<BranchClosure>();
}

internal sealed class RegionConfiguration : IEntityTypeConfiguration<Region>
{
    public void Configure(EntityTypeBuilder<Region> region)
    {
        region.ToTable("Regions");
        region.Property(r => r.Code).HasMaxLength(3).IsUnicode(false);
        region.HasIndex(r => r.Code).IsUnique();
        region.Property(r => r.Name).HasMaxLength(100);
        region.Property(r => r.Currency).HasConversion<string>().HasMaxLength(3).IsUnicode(false);
        region.Property(r => r.TaxRate).HasPrecision(5, 4);
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> branch)
    {
        branch.ToTable("Branches");
        branch.Property(b => b.Code).HasMaxLength(5).IsUnicode(false);
        branch.HasIndex(b => b.Code).IsUnique();
        branch.Property(b => b.Name).HasMaxLength(100);
        branch.Property(b => b.Slug).HasMaxLength(Slugs.MaxLength).IsUnicode(false);
        branch.HasIndex(b => b.Slug).IsUnique();
        branch.Property(b => b.RemindersEnabled).HasDefaultValue(true).ValueGeneratedNever();
        branch.Property(b => b.TimeZoneId).HasMaxLength(64).IsUnicode(false);
        branch.Property(b => b.AddressLine).HasMaxLength(200);
        branch.Property(b => b.City).HasMaxLength(100);
        branch.Property(b => b.Postcode).HasMaxLength(10).IsUnicode(false);
        branch.Property(b => b.Phone).HasMaxLength(30).IsUnicode(false);
        branch.Property(b => b.RowVersion).IsRowVersion();

        branch.HasOne(b => b.Region).WithMany(r => r.Branches).HasForeignKey(b => b.RegionId).OnDelete(DeleteBehavior.Restrict);
        branch.HasMany(b => b.OpeningHours).WithOne().HasForeignKey(h => h.BranchId).OnDelete(DeleteBehavior.Cascade);
        branch.HasMany(b => b.Closures).WithOne().HasForeignKey(c => c.BranchId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class BranchOpeningHoursConfiguration : IEntityTypeConfiguration<BranchOpeningHours>
{
    public void Configure(EntityTypeBuilder<BranchOpeningHours> hours)
    {
        hours.ToTable("BranchOpeningHours");
        hours.HasKey(h => new { h.BranchId, h.DayOfWeek });
        hours.Property(h => h.OpensAt).HasPrecision(0);
        hours.Property(h => h.ClosesAt).HasPrecision(0);
    }
}

internal sealed class BranchClosureConfiguration : IEntityTypeConfiguration<BranchClosure>
{
    public void Configure(EntityTypeBuilder<BranchClosure> closure)
    {
        closure.ToTable("BranchClosures");
        closure.HasIndex(c => new { c.BranchId, c.Date }).IsUnique();
        closure.Property(c => c.Reason).HasMaxLength(200);
    }
}

/// <summary>A user's home branch and region are real rows; neither can be deleted while users point at it.</summary>
internal sealed class UserScopeConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> user)
    {
        user.HasOne<Branch>().WithMany().HasForeignKey(u => u.HomeBranchId).OnDelete(DeleteBehavior.Restrict);
        user.HasOne<Region>().WithMany().HasForeignKey(u => u.RegionId).OnDelete(DeleteBehavior.Restrict);
    }
}

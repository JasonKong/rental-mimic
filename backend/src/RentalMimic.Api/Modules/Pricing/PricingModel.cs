using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Pricing;

internal static class PricingDb
{
    public static DbSet<PriceList> PriceLists(this AppDbContext db) => db.Set<PriceList>();

    public static DbSet<PriceRate> PriceRates(this AppDbContext db) => db.Set<PriceRate>();
}

internal sealed class PriceListConfiguration : IEntityTypeConfiguration<PriceList>
{
    public void Configure(EntityTypeBuilder<PriceList> list)
    {
        list.ToTable("PriceLists", table => table.HasCheckConstraint(
            "CK_PriceLists_Owner", "[RegionId] IS NULL OR [CustomerId] IS NULL"));
        list.Property(l => l.Name).HasMaxLength(100);
        list.Property(l => l.Currency).HasConversion<string>().HasMaxLength(3).IsUnicode(false);
        list.HasOne(l => l.Region).WithMany().HasForeignKey(l => l.RegionId).OnDelete(DeleteBehavior.Restrict);
        list.HasOne(l => l.Customer).WithMany().HasForeignKey(l => l.CustomerId).OnDelete(DeleteBehavior.Restrict);

        // The regional and default lists: SQL Server treats NULLs as equal in a unique index, so the
        // default list also has at most one version per date. A customer's lists (M9) are left out
        // here, and have one version per currency and date of their own.
        list.HasIndex(l => new { l.RegionId, l.ValidFrom }).IsUnique().HasFilter("[CustomerId] IS NULL");
        list.HasIndex(l => new { l.CustomerId, l.Currency, l.ValidFrom }).IsUnique().HasFilter("[CustomerId] IS NOT NULL");
        list.Property(l => l.RowVersion).IsRowVersion();
        list.HasMany(l => l.Rates).WithOne().HasForeignKey(r => r.PriceListId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PriceRateConfiguration : IEntityTypeConfiguration<PriceRate>
{
    public void Configure(EntityTypeBuilder<PriceRate> rate)
    {
        rate.ToTable("PriceRates", table => table.HasCheckConstraint(
            "CK_PriceRates_Amounts",
            "[DayRate] > 0 AND [WeekRate] > 0 AND [MonthRate] > 0 AND [MinimumCharge] >= 0"
            + " AND ([HalfDayRate] IS NULL OR ([HalfDayRate] > 0 AND [HalfDayRate] <= [DayRate]))"
            + " AND ([WeekendRate] IS NULL OR [WeekendRate] >= [DayRate])"
            + " AND ([LongTermRate] IS NULL OR ([LongTermRate] > 0 AND [LongTermRate] <= [MonthRate]))"));
        rate.HasKey(r => new { r.PriceListId, r.ProductId });
        rate.HasOne<Product>().WithMany().HasForeignKey(r => r.ProductId).OnDelete(DeleteBehavior.Restrict);
        rate.HasIndex(r => r.ProductId);
        rate.Property(r => r.HalfDayRate).HasPrecision(19, 4);
        rate.Property(r => r.DayRate).HasPrecision(19, 4);
        rate.Property(r => r.WeekRate).HasPrecision(19, 4);
        rate.Property(r => r.MonthRate).HasPrecision(19, 4);
        rate.Property(r => r.MinimumCharge).HasPrecision(19, 4);
        rate.Property(r => r.WeekendRate).HasPrecision(19, 4);
        rate.Property(r => r.LongTermRate).HasPrecision(19, 4);
    }
}

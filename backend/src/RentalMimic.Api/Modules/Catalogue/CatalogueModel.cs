using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Catalogue;

internal static class CatalogueDb
{
    public static DbSet<Category> Categories(this AppDbContext db) => db.Set<Category>();

    public static DbSet<Product> Products(this AppDbContext db) => db.Set<Product>();

    public static DbSet<Asset> Assets(this AppDbContext db) => db.Set<Asset>();

    public static DbSet<ProductImage> ProductImages(this AppDbContext db) => db.Set<ProductImage>();

    public static DbSet<AssetStatusChange> AssetStatusChanges(this AppDbContext db) => db.Set<AssetStatusChange>();

    public static DbSet<Repair> Repairs(this AppDbContext db) => db.Set<Repair>();
}

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> category)
    {
        category.ToTable("Categories");
        category.Property(c => c.Name).HasMaxLength(50);
        category.Property(c => c.Slug).HasMaxLength(Slugs.MaxLength).IsUnicode(false);
        category.HasIndex(c => c.Slug).IsUnique();

        // No filter: SQL Server treats NULLs as equal in a unique index, so top-level names are unique too.
        category.HasIndex(c => new { c.ParentId, c.Name }).IsUnique().HasFilter(null);
        category.HasOne(c => c.Parent).WithMany(c => c.Children).HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    private static readonly JsonSerializerOptions SpecJson = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Product> product)
    {
        product.ToTable("Products", table =>
        {
            table.HasCheckConstraint("CK_Products_Specs", "ISJSON([Specs]) = 1");

            // The board's late returns rely on it (CatalogueRules.MaxTurnaroundMinutes).
            table.HasCheckConstraint("CK_Products_Turnaround", $"[TurnaroundMinutes] BETWEEN 0 AND {CatalogueRules.MaxTurnaroundMinutes}");
            table.HasCheckConstraint(
                "CK_Products_Service",
                $"([ServiceIntervalDays] IS NULL OR [ServiceIntervalDays] BETWEEN 1 AND {CatalogueRules.MaxServiceIntervalDays}) AND [ServiceMinutes] BETWEEN 1 AND {CatalogueRules.MaxServiceMinutes}");
        });
        product.Property(p => p.ServiceMinutes).HasDefaultValue(CatalogueRules.DefaultServiceMinutes).ValueGeneratedNever();
        product.Property(p => p.Sku).HasMaxLength(20).IsUnicode(false);
        product.HasIndex(p => p.Sku).IsUnique();
        product.Property(p => p.Name).HasMaxLength(100);
        product.Property(p => p.Slug).HasMaxLength(Slugs.MaxLength).IsUnicode(false);
        product.HasIndex(p => p.Slug).IsUnique();

        // The product list is ordered by name and then SKU, so both indexes carry the SKU too: a
        // page is then read in index order, without sorting every matching product first.
        product.HasIndex(p => new { p.Name, p.Sku });
        product.HasIndex(p => new { p.CategoryId, p.Name, p.Sku });
        product.Property(p => p.Description).HasMaxLength(2000);
        product.Property(p => p.RowVersion).IsRowVersion();

        product.Property(p => p.Specs)
            .HasConversion(
                specs => JsonSerializer.Serialize(specs, SpecJson),
                json => JsonSerializer.Deserialize<List<ProductSpec>>(json, SpecJson) ?? new List<ProductSpec>(),
                new ValueComparer<List<ProductSpec>>(
                    (a, b) => a!.SequenceEqual(b!),
                    specs => specs.Aggregate(0, (hash, spec) => HashCode.Combine(hash, spec.GetHashCode())),
                    specs => specs.ToList()))
            .HasColumnType("nvarchar(max)");

        product.HasOne(p => p.Category).WithMany(c => c.Products).HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProductImageConfiguration : IEntityTypeConfiguration<ProductImage>
{
    public void Configure(EntityTypeBuilder<ProductImage> image)
    {
        image.ToTable("ProductImages", table =>
        {
            table.HasCheckConstraint("CK_ProductImages_Size", "[Width] > 0 AND [Height] > 0 AND [ByteSize] > 0");
        });
        image.Property(i => i.Key).HasMaxLength(80).IsUnicode(false);
        image.Property(i => i.ContentType).HasMaxLength(20).IsUnicode(false);
        image.Property(i => i.AltText).HasMaxLength(CatalogueRules.MaxAltTextLength);

        // A product's images are read in order; the image endpoint and deletes look rows up by key.
        image.HasIndex(i => new { i.ProductId, i.SortOrder });
        image.HasIndex(i => i.Key);
        image.HasOne<Product>().WithMany(p => p.Images).HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AssetConfiguration : IEntityTypeConfiguration<Asset>
{
    public void Configure(EntityTypeBuilder<Asset> asset)
    {
        asset.ToTable("Assets");
        asset.Property(a => a.AssetTag).HasMaxLength(8).IsUnicode(false);
        asset.HasIndex(a => a.AssetTag).IsUnique();
        asset.Property(a => a.SerialNumber).HasMaxLength(50);
        asset.Property(a => a.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        asset.Property(a => a.RowVersion).IsRowVersion();

        // Stock per product, branch and status (the product page, and availability from M3 on).
        asset.HasIndex(a => new { a.ProductId, a.BranchId, a.Status });
        // The asset list at a branch, by status and in tag order, without reading the tag index whole.
        asset.HasIndex(a => new { a.BranchId, a.Status, a.AssetTag });

        asset.HasOne(a => a.Product).WithMany().HasForeignKey(a => a.ProductId).OnDelete(DeleteBehavior.Restrict);
        asset.HasOne<Branch>().WithMany().HasForeignKey(a => a.BranchId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AssetStatusChangeConfiguration : IEntityTypeConfiguration<AssetStatusChange>
{
    public const int MaxReasonLength = 200;

    public void Configure(EntityTypeBuilder<AssetStatusChange> change)
    {
        change.ToTable("AssetStatusChanges");
        change.Property(c => c.FromStatus).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        change.Property(c => c.ToStatus).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        change.Property(c => c.Reason).HasMaxLength(MaxReasonLength);
        change.HasIndex(c => new { c.AssetId, c.At });

        change.HasOne<Asset>().WithMany().HasForeignKey(c => c.AssetId).OnDelete(DeleteBehavior.Restrict);
        change.HasOne<AppUser>().WithMany().HasForeignKey(c => c.By).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RepairConfiguration : IEntityTypeConfiguration<Repair>
{
    public const int MaxTextLength = 500;
    public const decimal MaxCost = 1_000_000m;

    public const int MaxRepairerLength = 100;

    public const int MaxLines = 50;

    public void Configure(EntityTypeBuilder<Repair> repair)
    {
        repair.ToTable("Repairs", table =>
        {
            table.HasCheckConstraint("CK_Repairs_Closed", "([Status] = 'Open' AND [Outcome] IS NULL AND [ClosedAt] IS NULL AND [ClosedBy] IS NULL AND [Cost] IS NULL) OR ([Status] = 'Closed' AND [Outcome] IS NOT NULL AND [ClosedAt] IS NOT NULL AND [ClosedBy] IS NOT NULL)"
                + " OR ([Status] = 'Scheduled' AND [Outcome] IS NULL AND [ClosedAt] IS NULL AND [ClosedBy] IS NULL AND [Cost] IS NULL AND [ScheduledStartAt] IS NOT NULL)"
                + " OR ([Status] = 'Cancelled' AND [Outcome] IS NULL AND [ClosedAt] IS NOT NULL AND [ClosedBy] IS NOT NULL AND [Cost] IS NULL)");
            table.HasCheckConstraint("CK_Repairs_Cost", $"[Cost] IS NULL OR [Cost] BETWEEN 0 AND {MaxCost.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        });
        repair.Property(r => r.Description).HasMaxLength(MaxTextLength);
        repair.Property(r => r.ClosingNote).HasMaxLength(MaxTextLength);
        repair.Property(r => r.Lines).HasColumnType("nvarchar(max)").HasDefaultValue("[]");
        repair.Property(r => r.Repairer).HasMaxLength(MaxRepairerLength);
        repair.Property(r => r.RepairerReference).HasMaxLength(MaxRepairerLength);
        repair.Property(r => r.Status).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        repair.Property(r => r.Outcome).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        repair.Property(r => r.Cost).HasPrecision(19, 2);
        repair.Property(r => r.RowVersion).IsRowVersion();

        // One repair that is open or scheduled per unit, whoever asks and however many at once.
        repair.HasIndex(r => r.AssetId).IsUnique().HasFilter("[Status] IN ('Open', 'Scheduled')").HasDatabaseName("UX_Repairs_OpenPerAsset");
        repair.HasIndex(r => new { r.AssetId, r.OpenedAt });
        repair.HasIndex(r => r.OrderId).HasFilter("[OrderId] IS NOT NULL");

        repair.HasOne<Asset>().WithMany().HasForeignKey(r => r.AssetId).OnDelete(DeleteBehavior.Restrict);
        repair.HasOne<AppUser>().WithMany().HasForeignKey(r => r.OpenedBy).OnDelete(DeleteBehavior.Restrict);
        repair.HasOne<AppUser>().WithMany().HasForeignKey(r => r.ClosedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

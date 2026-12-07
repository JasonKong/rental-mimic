using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>Catalogue rows written straight to the database.</summary>
public static class CatalogueTestData
{
    public static async Task<Category> CreateCategoryAsync(
        this ApiFactory api, string name, Category? parent = null, int sortOrder = 0, string? slug = null)
    {
        slug ??= await api.FreeSlugAsync(db => db.Set<Category>().Select(c => c.Slug), name);
        var category = new Category { Name = name, Slug = slug, ParentId = parent?.Id, SortOrder = sortOrder };
        await api.SaveAsync(category);
        return category;
    }

    public static async Task<Product> CreateProductAsync(
        this ApiFactory api,
        Category category,
        string sku,
        string name,
        bool isActive = true,
        int turnaroundMinutes = 60,
        params ProductSpec[] specs)
    {
        var product = new Product
        {
            CategoryId = category.Id,
            Sku = sku,
            Name = name,
            Slug = await api.FreeSlugAsync(db => db.Set<Product>().Select(p => p.Slug), name),
            Description = $"A made-up {name.ToLowerInvariant()}.",
            Specs = [.. specs],
            TurnaroundMinutes = turnaroundMinutes,
            IsActive = isActive,
        };
        await api.SaveAsync(product);
        return product;
    }

    public static async Task<Asset> CreateAssetAsync(
        this ApiFactory api, Product product, Branch branch, string tag, AssetStatus status = AssetStatus.InService)
    {
        var asset = new Asset
        {
            ProductId = product.Id,
            BranchId = branch.Id,
            AssetTag = tag,
            SerialNumber = $"SN-{tag}",
            Status = status,
            AcquiredOn = new DateOnly(2026, 6, 1),
        };
        await api.SaveAsync(asset);
        return asset;
    }
}

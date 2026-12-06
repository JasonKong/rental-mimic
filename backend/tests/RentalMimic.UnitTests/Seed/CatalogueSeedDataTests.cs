using FluentValidation;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Seed;

namespace RentalMimic.UnitTests.Seed;

/// <summary>The catalogue seed passes the same rules as data entered through the API.</summary>
public sealed class CatalogueSeedDataTests
{
    private static readonly IReadOnlyList<CatalogueSeedData.CategorySeed> Categories = CatalogueSeedData.Categories;
    private static readonly IReadOnlyList<CatalogueSeedData.ProductSeed> Products = CatalogueSeedData.Products;
    private static readonly IReadOnlyList<CatalogueSeedData.AssetSeed> Assets = CatalogueSeedData.Assets;

    [Fact]
    public void Categories_are_four_top_level_ones_with_two_subcategories_each()
    {
        var validator = new CreateCategoryRequestValidator();
        Assert.All(Categories, c => AssertValid(validator, new CreateCategoryRequest(c.Name)));

        var topLevel = Categories.Where(c => c.ParentName is null).Select(c => c.Name).ToList();
        Assert.Equal(4, topLevel.Count);
        Assert.Equal(topLevel.Count, topLevel.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var subcategories = Categories.Where(c => c.ParentName is not null).ToList();
        Assert.Equal(8, subcategories.Count);
        Assert.All(subcategories, c => Assert.Contains(c.ParentName, topLevel));
        Assert.All(topLevel, name => Assert.Equal(2, subcategories.Count(c => c.ParentName == name)));
        Assert.Equal(subcategories.Count, subcategories.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var firstSubcategory = Categories.Select((c, index) => (c, index)).First(x => x.c.ParentName is not null).index;
        Assert.All(Categories.Take(firstSubcategory), c => Assert.Null(c.ParentName));
    }

    [Fact]
    public void Products_pass_the_product_rules_with_unique_skus_in_subcategories()
    {
        var validator = new CreateProductRequestValidator();
        foreach (var p in Products)
        {
            AssertValid(validator, new CreateProductRequest(p.Sku, p.Name, p.Description, 1, [.. p.Specs], p.TurnaroundMinutes));
            Assert.Contains(Categories, c => c.ParentName is not null && c.Name == p.CategoryName);
        }

        Assert.Equal(60, Products.Count);
        Assert.Equal(Products.Count, Products.Select(p => p.Sku).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Categories.Where(c => c.ParentName is not null), c => Assert.Contains(Products, p => p.CategoryName == c.Name));
        Assert.Equal(CatalogueSeedData.InactiveSkus.Order(), Products.Where(p => !p.IsActive).Select(p => p.Sku).Order());
    }

    [Fact]
    public void Assets_pass_the_asset_rules_with_unique_tags_for_seeded_products_and_branches()
    {
        var validator = new CreateAssetRequestValidator();
        foreach (var a in Assets)
        {
            AssertValid(validator, new CreateAssetRequest(a.AssetTag, 1, 1, a.SerialNumber, a.AcquiredOn));
            Assert.Contains(Products, p => p.Sku == a.Sku);
            Assert.Contains(SeedData.Branches, b => b.Code == a.BranchCode);
        }

        Assert.Equal(CatalogueSeedData.AssetCount, Assets.Count);
        Assert.Equal(Assets.Count, Assets.Select(a => a.AssetTag).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Products, p => Assert.Contains(Assets, a => a.Sku == p.Sku));
        Assert.All(SeedData.Branches, b => Assert.Contains(Assets, a => a.BranchCode == b.Code));
    }

    [Fact]
    public void Assets_were_acquired_before_the_seed_was_written()
    {
        // Never after today at any branch, whenever the seed runs.
        Assert.All(Assets, a => Assert.InRange(a.AcquiredOn, new DateOnly(2019, 1, 1), new DateOnly(2026, 10, 31)));
    }

    [Fact]
    public void A_few_assets_are_under_repair_or_retired_with_a_valid_reason()
    {
        var validator = new ChangeAssetStatusRequestValidator();
        var outOfService = Assets.Where(a => a.Status != AssetStatus.InService).ToList();
        foreach (var a in outOfService)
        {
            AssertValid(validator, new ChangeAssetStatusRequest(a.Status, a.Reason!));
            Assert.InRange(a.HoursAgo, 1, 21 * 24);
        }

        Assert.All(Assets.Where(a => a.Status == AssetStatus.InService), a => Assert.Null(a.Reason));
        Assert.InRange(Assets.Count(a => a.Status == AssetStatus.UnderRepair), 6, 60);
        Assert.InRange(Assets.Count(a => a.Status == AssetStatus.Retired), 1, 15);
    }

    [Fact]
    public void Generating_again_gives_the_same_assets()
    {
        Assert.Equal(Assets, CatalogueSeedData.GenerateAssets());
    }

    private static void AssertValid<T>(IValidator<T> validator, T value)
    {
        var result = validator.Validate(value);
        Assert.True(result.IsValid, $"{value}: {string.Join(" ", result.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"))}");
    }
}

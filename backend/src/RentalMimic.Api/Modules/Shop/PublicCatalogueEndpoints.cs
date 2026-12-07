using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>A top-level category on the storefront, with its subcategories that hold active products.</summary>
public sealed record PublicCategory(string Slug, string Name, int ProductCount, IReadOnlyList<PublicSubcategory> Children);

/// <summary>A subcategory on the storefront and how many active products it holds.</summary>
public sealed record PublicSubcategory(string Slug, string Name, int ProductCount);

/// <summary>A category named on a product: where its page is and what it is called.</summary>
public sealed record PublicCategoryLink(string Slug, string Name);

/// <summary>A product in a list on the storefront.</summary>
public sealed record PublicProductSummary(string Slug, string Name, string Description, PublicCategoryLink Category);

/// <summary>One line of a product's specifications.</summary>
public sealed record PublicSpec(string Name, string Value);

/// <summary>A product's page on the storefront: its subcategory, that subcategory's parent, and its specifications.</summary>
public sealed record PublicProduct(
    string Slug,
    string Name,
    string Description,
    PublicCategoryLink Category,
    PublicCategoryLink TopCategory,
    IReadOnlyList<PublicSpec> Specs);

/// <summary>
/// The catalogue as a visitor sees it (M11): active products only, and only the categories that
/// hold one. Nothing internal: no SKUs, stock, turnaround, audit fields or row versions.
/// </summary>
public static class PublicCatalogueEndpoints
{
    public static RouteGroupBuilder MapPublicCatalogue(this RouteGroupBuilder publicApi)
    {
        publicApi.MapGet("/categories", ListCategoriesAsync).WithName("ListPublicCategories");
        publicApi.MapGet("/products", ListProductsAsync).WithName("ListPublicProducts");
        publicApi.MapGet("/products/{slug}", GetProductAsync)
            .WithName("GetPublicProduct")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return publicApi;
    }

    /// <summary>
    /// The category tree in the back office's order, keeping only the categories with an active
    /// product, directly or in a subcategory, and counting those products.
    /// </summary>
    private static async Task<Ok<List<PublicCategory>>> ListCategoriesAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.Categories().AsNoTracking()
            .Select(c => new
            {
                c.Id,
                c.ParentId,
                c.Slug,
                c.Name,
                c.SortOrder,
                Products = c.Products.Count(p => p.IsActive),
            })
            .ToListAsync(ct);

        var children = rows.Where(c => c.ParentId is not null && c.Products > 0).ToLookup(c => c.ParentId!.Value);
        var tree = rows.Where(c => c.ParentId is null)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(top => new PublicCategory(
                top.Slug,
                top.Name,
                children[top.Id].Sum(c => c.Products),
                children[top.Id]
                    .OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(c => new PublicSubcategory(c.Slug, c.Name, c.Products))
                    .ToList()))
            .Where(top => top.ProductCount > 0)
            .ToList();
        return TypedResults.Ok(tree);
    }

    /// <summary>
    /// Active products in name order, a page at a time. <paramref name="category"/> is a slug; a
    /// top-level category includes its subcategories, and an unknown one matches nothing.
    /// <paramref name="q"/> matches the name or the description.
    /// </summary>
    private static async Task<Ok<PagedResult<PublicProductSummary>>> ListProductsAsync(
        AppDbContext db, string? category, string? q, int? page, int? pageSize, CancellationToken ct)
    {
        var products = db.Products().AsNoTracking().Where(p => p.IsActive);
        if (!string.IsNullOrWhiteSpace(category))
        {
            var slug = category.Trim();
            products = products.Where(p => p.Category.Slug == slug || p.Category.Parent!.Slug == slug);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var text = q.Trim();
            products = products.Where(p => p.Name.Contains(text) || p.Description.Contains(text));
        }

        var result = await products
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new PublicProductSummary(p.Slug, p.Name, p.Description, new PublicCategoryLink(p.Category.Slug, p.Category.Name)))
            .ToPagedResultAsync(page, pageSize, ct);
        return TypedResults.Ok(result);
    }

    /// <summary>An active product by its slug; a product that is not active is not found.</summary>
    private static async Task<Results<Ok<PublicProduct>, ProblemHttpResult>> GetProductAsync(
        AppDbContext db, string slug, CancellationToken ct)
    {
        var product = await db.Products().AsNoTracking()
            .Include(p => p.Category).ThenInclude(c => c.Parent)
            .SingleOrDefaultAsync(p => p.Slug == slug && p.IsActive, ct);
        if (product is null)
        {
            return ApiProblem.NotFound("The product");
        }

        var top = product.Category.Parent!;
        return TypedResults.Ok(new PublicProduct(
            product.Slug,
            product.Name,
            product.Description,
            new PublicCategoryLink(product.Category.Slug, product.Category.Name),
            new PublicCategoryLink(top.Slug, top.Name),
            product.Specs.Select(s => new PublicSpec(s.Name, s.Value)).ToList()));
    }
}

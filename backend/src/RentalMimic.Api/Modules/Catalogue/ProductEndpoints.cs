using System.ComponentModel;
using System.Linq.Expressions;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>A product in a list. <c>UnitCount</c> counts its assets that are not retired.</summary>
public sealed record ProductSummary(
    int Id, string Sku, string Name, int CategoryId, string CategoryName, bool IsActive, int UnitCount);

public sealed record ProductResponse(
    int Id,
    string Sku,
    string Name,
    string Slug,
    string Description,
    int CategoryId,
    string CategoryName,
    int ParentCategoryId,
    string ParentCategoryName,
    IReadOnlyList<ProductSpec> Specs,
    int TurnaroundMinutes,
    int? ServiceIntervalDays,
    int ServiceMinutes,
    bool IsActive,
    string Version,
    IReadOnlyList<ProductImageResponse> Images);

/// <summary>How many of a product's assets a branch has, by status.</summary>
public sealed record BranchStock(
    int BranchId, string BranchCode, string BranchName, int InService, int UnderRepair, int Retired);

/// <summary>The fields a product's create and update requests share.</summary>
public interface IProductDetails
{
    string Sku { get; }

    string Name { get; }

    /// <summary>The storefront's name for the product (M11). Left out, a new product gets one made from its name and a product being changed keeps its own.</summary>
    string? Slug { get; }

    string Description { get; }

    int CategoryId { get; }

    IReadOnlyList<ProductSpec> Specs { get; }

    int TurnaroundMinutes { get; }

    /// <summary>Days between services of a unit (M19); null for no schedule.</summary>
    int? ServiceIntervalDays { get; }

    /// <summary>How long a service usually takes (M19).</summary>
    int ServiceMinutes { get; }
}

public sealed record CreateProductRequest(
    string Sku,
    string Name,
    string Description,
    int CategoryId,
    IReadOnlyList<ProductSpec> Specs,
    int TurnaroundMinutes,
    string? Slug = null,
    int? ServiceIntervalDays = null,
    int ServiceMinutes = CatalogueRules.DefaultServiceMinutes) : IProductDetails;

public sealed record UpdateProductRequest(
    string Sku,
    string Name,
    string Description,
    int CategoryId,
    IReadOnlyList<ProductSpec> Specs,
    int TurnaroundMinutes,
    bool IsActive,
    string? Slug = null,
    int? ServiceIntervalDays = null,
    int ServiceMinutes = CatalogueRules.DefaultServiceMinutes) : IProductDetails;

internal sealed class ProductDetailsValidator : AbstractValidator<IProductDetails>
{
    public const int MaxSpecs = 20;

    public ProductDetailsValidator()
    {
        RuleFor(p => p.Sku).NotEmpty().WithMessage("Enter a SKU.")
            .MaximumLength(20).WithMessage("Use at most 20 characters.")
            .Must(CatalogueRules.IsSku).WithMessage("Use capital letters and digits, with single hyphens between them, such as EXC-17.");
        RuleFor(p => p.Name).NotEmpty().WithMessage("Enter a name.")
            .MaximumLength(100).WithMessage("Use at most 100 characters.");
        RuleFor(p => p.Slug).ValidSlug();
        RuleFor(p => p.Description).MaximumLength(2000).WithMessage("Use at most 2,000 characters.");
        RuleFor(p => p.CategoryId).GreaterThan(0).WithMessage(ProductEndpoints.ChooseSubcategory);
        RuleFor(p => p.TurnaroundMinutes).InclusiveBetween(0, CatalogueRules.MaxTurnaroundMinutes)
            .WithMessage("Use 0 to 10,080 minutes (one week).");
        RuleFor(p => p.ServiceIntervalDays).InclusiveBetween(1, CatalogueRules.MaxServiceIntervalDays)
            .When(p => p.ServiceIntervalDays is not null)
            .WithMessage($"Use 1 to {CatalogueRules.MaxServiceIntervalDays} days, or leave it empty for no schedule.");
        RuleFor(p => p.ServiceMinutes).InclusiveBetween(1, CatalogueRules.MaxServiceMinutes)
            .WithMessage("Use 1 to 10,080 minutes (one week).");
        RuleFor(p => p.Specs).Must(specs => specs.Count <= MaxSpecs).WithMessage($"Use at most {MaxSpecs} specifications.");
        RuleForEach(p => p.Specs).ChildRules(spec =>
        {
            spec.RuleFor(s => s.Name).NotEmpty().WithMessage("Enter a name.")
                .MaximumLength(50).WithMessage("Use at most 50 characters.");
            spec.RuleFor(s => s.Value).NotEmpty().WithMessage("Enter a value.")
                .MaximumLength(200).WithMessage("Use at most 200 characters.");
        });
        RuleFor(p => p.Specs).Custom((specs, context) =>
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < specs.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(specs[i].Name) && !seen.Add(specs[i].Name.Trim()))
                {
                    context.AddFailure($"Specs[{i}].Name", "This name is already listed.");
                }
            }
        });
    }
}

public sealed class CreateProductRequestValidator : AbstractValidator<CreateProductRequest>
{
    public CreateProductRequestValidator() => Include(new ProductDetailsValidator());
}

public sealed class UpdateProductRequestValidator : AbstractValidator<UpdateProductRequest>
{
    public UpdateProductRequestValidator() => Include(new ProductDetailsValidator());
}

public static class ProductEndpoints
{
    internal const string ChooseSubcategory = "Choose a subcategory.";

    private static readonly string[] SortOptions = ["name", "-name", "sku", "-sku"];

    public static RouteGroupBuilder MapProducts(this RouteGroupBuilder api)
    {
        var products = api.MapGroup("/products").WithTags("Catalogue");

        products.MapGet("", ListAsync).WithName("ListProducts").ProducesValidationProblem();
        products.MapGet("/{id:int}", GetAsync).WithName("GetProduct").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);
        products.MapGet("/{id:int}/stock", GetStockAsync).WithName("GetProductStock").ProducesProblem(StatusCodes.Status404NotFound);
        products.MapPost("", CreateAsync)
            .WithName("CreateProduct")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<CreateProductRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        products.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateProduct")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<UpdateProductRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    /// <summary>Products a page at a time. A top-level <c>categoryId</c> includes the products of its subcategories.</summary>
    private static async Task<Results<Ok<PagedResult<ProductSummary>>, ValidationProblem>> ListAsync(
        [Description("Part of a SKU or name; case does not matter.")] string? q,
        [Description("Only products in this category, or in its subcategories when it is a top-level category.")] int? categoryId,
        [Description("Only active (true) or inactive (false) products.")] bool? active,
        [Description("name (the default), -name, sku or -sku; a leading minus sorts in descending order.")] string? sort,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        CancellationToken ct)
    {
        var order = string.IsNullOrEmpty(sort) ? "name" : sort;
        if (!SortOptions.Contains(order, StringComparer.Ordinal))
        {
            return ApiProblem.Validation("sort", "Sort by name, -name, sku or -sku.");
        }

        var query = db.Products().AsNoTracking();
        if (categoryId is { } category)
        {
            // The category and its subcategories first, so the product filter is a plain IN on
            // CategoryId that can seek its index; an OR across the join cannot.
            var categoryIds = await db.Categories()
                .Where(c => c.Id == category || c.ParentId == category)
                .Select(c => c.Id)
                .ToListAsync(ct);
            query = query.Where(p => categoryIds.Contains(p.CategoryId));
        }

        if (active is { } isActive)
        {
            query = query.Where(p => p.IsActive == isActive);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(p => p.Sku.Contains(term) || p.Name.Contains(term));
        }

        query = order switch
        {
            "-name" => query.OrderByDescending(p => p.Name).ThenBy(p => p.Sku),
            "sku" => query.OrderBy(p => p.Sku),
            "-sku" => query.OrderByDescending(p => p.Sku),
            _ => query.OrderBy(p => p.Name).ThenBy(p => p.Sku),
        };

        return TypedResults.Ok(await query.Select(ToSummary(db)).ToPagedResultAsync(page, pageSize, ct));
    }

    private static async Task<Results<Ok<ProductResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        var product = await WithCategories(db.Products().AsNoTracking()).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null)
        {
            return NotFound();
        }

        ETags.Write(response, product.RowVersion);
        return TypedResults.Ok(ToResponse(product));
    }

    /// <summary>The branches that hold the product's assets, by branch code, with counts per status.</summary>
    private static async Task<Results<Ok<List<BranchStock>>, ProblemHttpResult>> GetStockAsync(
        int id, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Products().AnyAsync(p => p.Id == id, ct))
        {
            return NotFound();
        }

        var counts = await db.Assets()
            .Where(a => a.ProductId == id)
            .GroupBy(a => new { a.BranchId, a.Status })
            .Select(g => new { g.Key.BranchId, g.Key.Status, Count = g.Count() })
            .ToListAsync(ct);
        var branchIds = counts.Select(c => c.BranchId).Distinct().ToList();
        var branches = await db.Set<Branch>().AsNoTracking()
            .Where(b => branchIds.Contains(b.Id))
            .OrderBy(b => b.Code)
            .Select(b => new { b.Id, b.Code, b.Name })
            .ToListAsync(ct);

        int Count(int branchId, AssetStatus status) =>
            counts.SingleOrDefault(c => c.BranchId == branchId && c.Status == status)?.Count ?? 0;

        return TypedResults.Ok(branches
            .Select(b => new BranchStock(
                b.Id, b.Code, b.Name, Count(b.Id, AssetStatus.InService), Count(b.Id, AssetStatus.UnderRepair), Count(b.Id, AssetStatus.Retired)))
            .ToList());
    }

    private static async Task<Results<Created<ProductResponse>, ValidationProblem>> CreateAsync(
        CreateProductRequest request, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        if (await db.Products().AnyAsync(p => p.Sku == request.Sku, ct))
        {
            return SkuTaken(request.Sku);
        }

        var category = await FindSubcategoryAsync(db, request.CategoryId, ct);
        if (category is null)
        {
            return NoSuchSubcategory();
        }

        if (request.Slug is { } wanted && await db.Products().AnyAsync(p => p.Slug == wanted, ct))
        {
            return SlugTaken(wanted);
        }

        var product = new Product();
        Apply(product, request, category);
        product.Slug = request.Slug ?? await Slugs.FirstFreeAsync(db.Products().Select(p => p.Slug), Slugs.From(product.Name), ct);
        db.Add(product);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception, SlugIndex))
        {
            return SlugTaken(product.Slug);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return SkuTaken(request.Sku);
        }

        ETags.Write(response, product.RowVersion);
        return TypedResults.Created($"/api/products/{product.Id}", ToResponse(product));
    }

    /// <summary>Needs <c>If-Match</c> with the version that was loaded; the SKU can change.</summary>
    private static async Task<Results<Ok<ProductResponse>, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        int id, UpdateProductRequest request, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var product = await WithCategories(db.Products()).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null)
        {
            return NotFound();
        }

        if (ETags.CheckIfMatch(http.Request, product.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        if (request.Sku != product.Sku && await db.Products().AnyAsync(p => p.Sku == request.Sku && p.Id != id, ct))
        {
            return SkuTaken(request.Sku);
        }

        if (request.Slug is { } wanted && wanted != product.Slug && await db.Products().AnyAsync(p => p.Slug == wanted && p.Id != id, ct))
        {
            return SlugTaken(wanted);
        }

        var category = request.CategoryId == product.CategoryId
            ? product.Category
            : await FindSubcategoryAsync(db, request.CategoryId, ct);
        if (category is null)
        {
            return NoSuchSubcategory();
        }

        Apply(product, request, category);
        product.Slug = request.Slug ?? product.Slug;
        product.IsActive = request.IsActive;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception, SlugIndex))
        {
            return SlugTaken(product.Slug);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return SkuTaken(request.Sku);
        }

        ETags.Write(http.Response, product.RowVersion);
        return TypedResults.Ok(ToResponse(product));
    }

    private static IQueryable<Product> WithCategories(IQueryable<Product> products) =>
        products.Include(p => p.Category).ThenInclude(c => c.Parent).Include(p => p.Images);

    /// <summary>A subcategory, with its parent loaded; null for a top-level or missing category.</summary>
    private static Task<Category?> FindSubcategoryAsync(AppDbContext db, int id, CancellationToken ct) =>
        db.Categories().Include(c => c.Parent).SingleOrDefaultAsync(c => c.Id == id && c.ParentId != null, ct);

    private static void Apply(Product product, IProductDetails details, Category category)
    {
        product.Sku = details.Sku;
        product.Name = details.Name.Trim();
        product.Description = details.Description.Trim();
        product.Category = category;
        product.Specs = [.. details.Specs.Select(s => new ProductSpec(s.Name.Trim(), s.Value.Trim()))];
        product.TurnaroundMinutes = details.TurnaroundMinutes;
        product.ServiceIntervalDays = details.ServiceIntervalDays;
        product.ServiceMinutes = details.ServiceMinutes;
    }

    private static Expression<Func<Product, ProductSummary>> ToSummary(AppDbContext db) =>
        p => new ProductSummary(
            p.Id,
            p.Sku,
            p.Name,
            p.CategoryId,
            p.Category.Name,
            p.IsActive,
            db.Assets().Count(a => a.ProductId == p.Id && a.Status != AssetStatus.Retired));

    private static ProductResponse ToResponse(Product p) => new(
        p.Id,
        p.Sku,
        p.Name,
        p.Slug,
        p.Description,
        p.CategoryId,
        p.Category.Name,
        p.Category.Parent!.Id,
        p.Category.Parent.Name,
        p.Specs,
        p.TurnaroundMinutes,
        p.ServiceIntervalDays,
        p.ServiceMinutes,
        p.IsActive,
        ETags.ToVersion(p.RowVersion),
        p.Images.OrderBy(i => i.SortOrder).Select(ProductImageEndpoints.ToResponse).ToList());

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The product");

    private const string SlugIndex = "IX_Products_Slug";

    private static ValidationProblem SlugTaken(string slug) =>
        ApiProblem.Validation("slug", $"Another product already uses {slug}.");

    private static ValidationProblem SkuTaken(string sku) => ApiProblem.Validation("sku", $"SKU {sku} is already used.");

    private static ValidationProblem NoSuchSubcategory() => ApiProblem.Validation("categoryId", ChooseSubcategory);
}

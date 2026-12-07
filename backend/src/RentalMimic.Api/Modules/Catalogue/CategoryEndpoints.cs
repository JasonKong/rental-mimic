using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>A category. <c>ProductCount</c> of a top-level category counts the products of its subcategories.</summary>
public sealed record CategoryResponse(int Id, int? ParentId, string Name, string Slug, int SortOrder, int ProductCount);

/// <summary>A top-level category with its subcategories, both in display order.</summary>
public sealed record CategoryTreeNode(int Id, string Name, string Slug, int SortOrder, int ProductCount, IReadOnlyList<CategoryResponse> Children);

/// <summary>
/// Without <c>parentId</c> the category is top-level; with it, a subcategory of that top-level
/// category. Without <c>slug</c> it gets one made from its name (M11).
/// </summary>
public sealed record CreateCategoryRequest(string Name, int? ParentId = null, string? Slug = null);

/// <summary>
/// Renames the category and moves it to <c>sortOrder</c>, its position among the categories with
/// the same parent (0 is first; a position past the end means last). Without <c>slug</c> it
/// keeps its own.
/// </summary>
public sealed record UpdateCategoryRequest(string Name, int SortOrder, string? Slug = null);

public sealed class CreateCategoryRequestValidator : AbstractValidator<CreateCategoryRequest>
{
    public CreateCategoryRequestValidator()
    {
        RuleFor(c => c.Name).ValidCategoryName();
        RuleFor(c => c.Slug).ValidSlug();
        RuleFor(c => c.ParentId).GreaterThan(0).When(c => c.ParentId is not null).WithMessage(CategoryEndpoints.ChooseTopLevel);
    }
}

public sealed class UpdateCategoryRequestValidator : AbstractValidator<UpdateCategoryRequest>
{
    public UpdateCategoryRequestValidator()
    {
        RuleFor(c => c.Name).ValidCategoryName();
        RuleFor(c => c.Slug).ValidSlug();
        RuleFor(c => c.SortOrder).GreaterThanOrEqualTo(0).WithMessage("Use 0 or more.");
    }
}

internal static class CategoryRuleExtensions
{
    public static IRuleBuilderOptions<T, string> ValidCategoryName<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().WithMessage("Enter a name.")
            .MaximumLength(50).WithMessage("Use at most 50 characters.");
}

public static class CategoryEndpoints
{
    internal const string ChooseTopLevel = "Choose a top-level category.";

    public static RouteGroupBuilder MapCategories(this RouteGroupBuilder api)
    {
        var categories = api.MapGroup("/categories").WithTags("Catalogue");

        categories.MapGet("", ListAsync).WithName("ListCategories");
        categories.MapGet("/{id:int}", GetAsync).WithName("GetCategory").ProducesProblem(StatusCodes.Status404NotFound);
        categories.MapPost("", CreateAsync)
            .WithName("CreateCategory")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<CreateCategoryRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        categories.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateCategory")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<UpdateCategoryRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        categories.MapDelete("/{id:int}", DeleteAsync)
            .WithName("DeleteCategory")
            .RequireAuthorization(Policies.Admin)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return api;
    }

    /// <summary>The whole tree: top-level categories and their subcategories, by sort order and then name.</summary>
    private static async Task<Ok<List<CategoryTreeNode>>> ListAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.Categories().AsNoTracking()
            .Select(c => new CategoryResponse(c.Id, c.ParentId, c.Name, c.Slug, c.SortOrder, c.Products.Count))
            .ToListAsync(ct);

        var children = rows.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);
        var tree = InDisplayOrder(rows.Where(c => c.ParentId is null))
            .Select(top =>
            {
                var subcategories = InDisplayOrder(children[top.Id]).ToList();
                return new CategoryTreeNode(top.Id, top.Name, top.Slug, top.SortOrder, subcategories.Sum(c => c.ProductCount), subcategories);
            })
            .ToList();
        return TypedResults.Ok(tree);
    }

    private static async Task<Results<Ok<CategoryResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, CancellationToken ct)
    {
        var category = await db.Categories().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        return category is null ? NotFound() : TypedResults.Ok(await ToResponseAsync(db, category, ct));
    }

    /// <summary>Adds the category after the others with the same parent.</summary>
    private static async Task<Results<Created<CategoryResponse>, ValidationProblem>> CreateAsync(
        CreateCategoryRequest request, AppDbContext db, CancellationToken ct)
    {
        if (request.ParentId is { } parentId
            && !await db.Categories().AnyAsync(c => c.Id == parentId && c.ParentId == null, ct))
        {
            return ApiProblem.Validation("parentId", ChooseTopLevel);
        }

        var name = request.Name.Trim();
        if (await NameTakenAsync(db, request.ParentId, name, exceptId: null, ct))
        {
            return NameTaken(name);
        }

        if (request.Slug is { } wanted && await db.Categories().AnyAsync(c => c.Slug == wanted, ct))
        {
            return SlugTaken(wanted);
        }

        var last = await db.Categories().Where(c => c.ParentId == request.ParentId).MaxAsync(c => (int?)c.SortOrder, ct);
        var slug = request.Slug ?? await Slugs.FirstFreeAsync(db.Categories().Select(c => c.Slug), Slugs.From(name), ct);
        var category = new Category { ParentId = request.ParentId, Name = name, Slug = slug, SortOrder = (last ?? -1) + 1 };
        db.Add(category);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception, SlugIndex))
        {
            return SlugTaken(slug);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return NameTaken(name);
        }

        return TypedResults.Created(
            $"/api/categories/{category.Id}",
            new CategoryResponse(category.Id, category.ParentId, category.Name, category.Slug, category.SortOrder, 0));
    }

    /// <summary>Renames the category and moves it; the categories with the same parent are renumbered from 0.</summary>
    private static async Task<Results<Ok<CategoryResponse>, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        int id, UpdateCategoryRequest request, AppDbContext db, CancellationToken ct)
    {
        var category = await db.Categories().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (category is null)
        {
            return NotFound();
        }

        var name = request.Name.Trim();
        if (await NameTakenAsync(db, category.ParentId, name, exceptId: id, ct))
        {
            return NameTaken(name);
        }

        if (request.Slug is { } wanted && wanted != category.Slug && await db.Categories().AnyAsync(c => c.Slug == wanted && c.Id != id, ct))
        {
            return SlugTaken(wanted);
        }

        var others = await db.Categories().Where(c => c.ParentId == category.ParentId && c.Id != id).ToListAsync(ct);
        var order = InDisplayOrder(others).ToList();
        order.Insert(Math.Min(request.SortOrder, order.Count), category);
        for (var position = 0; position < order.Count; position++)
        {
            order[position].SortOrder = position;
        }

        category.Name = name;
        category.Slug = request.Slug ?? category.Slug;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception, SlugIndex))
        {
            return SlugTaken(category.Slug);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return NameTaken(name);
        }

        return TypedResults.Ok(await ToResponseAsync(db, category, ct));
    }

    /// <summary>Only an empty category can go: no subcategories and no products.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(int id, AppDbContext db, CancellationToken ct)
    {
        var category = await db.Categories().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (category is null)
        {
            return NotFound();
        }

        if (await db.Categories().AnyAsync(c => c.ParentId == id, ct))
        {
            return InUse("The category still has subcategories.", "Delete them first.");
        }

        if (await db.Products().AnyAsync(p => p.CategoryId == id, ct))
        {
            return InUse("The category still has products.", "Move them to another category first.");
        }

        db.Remove(category);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsForeignKeyViolation(exception))
        {
            return InUse("The category was given products or subcategories while it was being deleted.", "Reload it.");
        }

        return TypedResults.NoContent();
    }

    private static IEnumerable<Category> InDisplayOrder(IEnumerable<Category> categories) =>
        categories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<CategoryResponse> InDisplayOrder(IEnumerable<CategoryResponse> categories) =>
        categories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Names compare without case, as the database's collation does.</summary>
    private static Task<bool> NameTakenAsync(AppDbContext db, int? parentId, string name, int? exceptId, CancellationToken ct) =>
        db.Categories().AnyAsync(c => c.ParentId == parentId && c.Name == name && c.Id != exceptId, ct);

    private static async Task<CategoryResponse> ToResponseAsync(AppDbContext db, Category category, CancellationToken ct)
    {
        var products = await db.Products().CountAsync(p => p.CategoryId == category.Id || p.Category.ParentId == category.Id, ct);
        return new CategoryResponse(category.Id, category.ParentId, category.Name, category.Slug, category.SortOrder, products);
    }

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The category");

    private static ProblemHttpResult InUse(string title, string detail) =>
        ApiProblem.Conflict(ErrorCodes.Conflict, title, detail);

    private const string SlugIndex = "IX_Categories_Slug";

    private static ValidationProblem SlugTaken(string slug) =>
        ApiProblem.Validation("slug", $"Another category already uses {slug}.");

    private static ValidationProblem NameTaken(string name) =>
        ApiProblem.Validation("name", $"There is already a category called {name} here.");
}

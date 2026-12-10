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

namespace RentalMimic.Api.Modules.Branches;

public sealed record BranchSummary(
    int Id, string Code, string Name, int RegionId, string RegionName, string City, string TimeZoneId, bool IsActive);

public sealed record BranchResponse(
    int Id,
    string Code,
    string Name,
    string Slug,
    int RegionId,
    string RegionCode,
    string RegionName,
    Currency Currency,
    string TimeZoneId,
    string AddressLine,
    string City,
    string Postcode,
    string Phone,
    bool IsActive,
    bool RemindersEnabled,
    string Version);

/// <summary>The fields a branch's create and update requests share.</summary>
public interface IBranchDetails
{
    string Name { get; }

    /// <summary>The storefront's name for the branch (M11). Left out, a new branch gets one made from its name and a branch being changed keeps its own.</summary>
    string? Slug { get; }

    int RegionId { get; }

    string TimeZoneId { get; }

    string AddressLine { get; }

    string City { get; }

    string Postcode { get; }

    string Phone { get; }
}

public sealed record CreateBranchRequest(
    string Code,
    string Name,
    int RegionId,
    string TimeZoneId,
    string AddressLine,
    string City,
    string Postcode,
    string Phone,
    string? Slug = null) : IBranchDetails;

public sealed record UpdateBranchRequest(
    string Name,
    int RegionId,
    string TimeZoneId,
    string AddressLine,
    string City,
    string Postcode,
    string Phone,
    bool IsActive,
    string? Slug = null) : IBranchDetails;

/// <summary>Whether a branch's customers get reminders (M19).</summary>
public sealed record SetRemindersRequest(bool Enabled);

internal sealed class BranchDetailsValidator : AbstractValidator<IBranchDetails>
{
    public BranchDetailsValidator()
    {
        RuleFor(b => b.Name).NotEmpty().WithMessage("Enter a name.")
            .MaximumLength(100).WithMessage("Use at most 100 characters.");
        RuleFor(b => b.Slug).ValidSlug();
        RuleFor(b => b.RegionId).GreaterThan(0).WithMessage("Choose a region.");
        RuleFor(b => b.TimeZoneId).Must(BranchRules.IsIanaTimeZone)
            .WithMessage("Choose a time zone such as Pacific/Auckland.");
        RuleFor(b => b.AddressLine).NotEmpty().WithMessage("Enter the street address.")
            .MaximumLength(200).WithMessage("Use at most 200 characters.");
        RuleFor(b => b.City).NotEmpty().WithMessage("Enter the city.")
            .MaximumLength(100).WithMessage("Use at most 100 characters.");
        RuleFor(b => b.Postcode).NotEmpty().WithMessage("Enter the postcode.")
            .MaximumLength(10).WithMessage("Use at most 10 characters.");
        RuleFor(b => b.Phone).NotEmpty().WithMessage("Enter a phone number.")
            .MaximumLength(30).WithMessage("Use at most 30 characters.")
            .Matches(@"^[0-9 +()\-]*\z").WithMessage("Use digits, spaces and + ( ) - only.");
    }
}

public sealed class CreateBranchRequestValidator : AbstractValidator<CreateBranchRequest>
{
    public CreateBranchRequestValidator()
    {
        RuleFor(b => b.Code).Must(BranchRules.IsBranchCode)
            .WithMessage("Use three capital letters and two digits, such as AKL01.");
        Include(new BranchDetailsValidator());
    }
}

public sealed class UpdateBranchRequestValidator : AbstractValidator<UpdateBranchRequest>
{
    public UpdateBranchRequestValidator() => Include(new BranchDetailsValidator());
}

public static class BranchEndpoints
{
    public static RouteGroupBuilder MapBranches(this RouteGroupBuilder api)
    {
        var branches = api.MapGroup("/branches").WithTags("Branches");

        branches.MapGet("", ListAsync).WithName("ListBranches");
        branches.MapGet("/{id:int}", GetAsync).WithName("GetBranch").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);
        branches.MapPost("", CreateAsync)
            .WithName("CreateBranch")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<CreateBranchRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        branches.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateBranch")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<UpdateBranchRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        branches.MapPut("/{id:int}/reminders", SetRemindersAsync)
            .WithName("SetBranchReminders")
            .RequireAuthorization(Policies.Admin)
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    private static readonly Expression<Func<Branch, BranchSummary>> ToSummary =
        b => new BranchSummary(b.Id, b.Code, b.Name, b.RegionId, b.Region.Name, b.City, b.TimeZoneId, b.IsActive);

    /// <summary>Branches by code. <c>q</c> matches part of the code, name or city.</summary>
    private static async Task<Ok<PagedResult<BranchSummary>>> ListAsync(
        [Description("Only branches in this region.")] int? regionId,
        [Description("Part of a branch code, name or city; case does not matter.")] string? q,
        [Description("Only active (true) or inactive (false) branches.")] bool? active,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        CancellationToken ct)
    {
        var query = db.Branches().AsNoTracking();
        if (regionId is { } region)
        {
            query = query.Where(b => b.RegionId == region);
        }

        if (active is { } isActive)
        {
            query = query.Where(b => b.IsActive == isActive);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(b => b.Code.Contains(term) || b.Name.Contains(term) || b.City.Contains(term));
        }

        return TypedResults.Ok(await query.OrderBy(b => b.Code).Select(ToSummary).ToPagedResultAsync(page, pageSize, ct));
    }

    private static async Task<Results<Ok<BranchResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        var branch = await db.Branches().AsNoTracking().Include(b => b.Region).SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null)
        {
            return ApiProblem.NotFound("The branch");
        }

        ETags.Write(response, branch.RowVersion);
        return TypedResults.Ok(ToResponse(branch));
    }

    private static async Task<Results<Created<BranchResponse>, ValidationProblem>> CreateAsync(
        CreateBranchRequest request, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        if (await db.Branches().AnyAsync(b => b.Code == request.Code, ct))
        {
            return CodeTaken(request.Code);
        }

        var region = await db.Regions().SingleOrDefaultAsync(r => r.Id == request.RegionId, ct);
        if (region is null)
        {
            return NoSuchRegion();
        }

        if (request.Slug is { } wanted && await db.Branches().AnyAsync(b => b.Slug == wanted, ct))
        {
            return SlugTaken(wanted);
        }

        var branch = new Branch { Code = request.Code, Region = region };
        Apply(branch, request);
        branch.Slug = request.Slug ?? await Slugs.FirstFreeAsync(db.Branches().Select(b => b.Slug), Slugs.From(branch.Name), ct);
        db.Add(branch);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception, SlugIndex))
        {
            return SlugTaken(branch.Slug);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return CodeTaken(request.Code);
        }

        ETags.Write(response, branch.RowVersion);
        return TypedResults.Created($"/api/branches/{branch.Id}", ToResponse(branch));
    }

    /// <summary>
    /// Needs <c>If-Match</c> with the version that was loaded. A save that lands between the
    /// check and this one fails EF Core's concurrency check, and also answers 412.
    /// </summary>
    private static async Task<Results<Ok<BranchResponse>, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        int id, UpdateBranchRequest request, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var branch = await db.Branches().Include(b => b.Region).SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null)
        {
            return ApiProblem.NotFound("The branch");
        }

        if (ETags.CheckIfMatch(http.Request, branch.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        if (request.RegionId != branch.RegionId)
        {
            var region = await db.Regions().SingleOrDefaultAsync(r => r.Id == request.RegionId, ct);
            if (region is null)
            {
                return NoSuchRegion();
            }

            branch.Region = region;
        }

        if (request.Slug is { } wanted && wanted != branch.Slug && await db.Branches().AnyAsync(b => b.Slug == wanted && b.Id != id, ct))
        {
            return SlugTaken(wanted);
        }

        Apply(branch, request);
        branch.Slug = request.Slug ?? branch.Slug;
        branch.IsActive = request.IsActive;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception, SlugIndex))
        {
            return SlugTaken(branch.Slug);
        }

        ETags.Write(http.Response, branch.RowVersion);
        return TypedResults.Ok(ToResponse(branch));
    }

    /// <summary>Turns the branch's pickup and return reminders (M19) on or off. Needs <c>If-Match</c>, like an update.</summary>
    private static async Task<Results<Ok<BranchResponse>, ProblemHttpResult>> SetRemindersAsync(
        int id, SetRemindersRequest request, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var branch = await db.Branches().Include(b => b.Region).SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null)
        {
            return ApiProblem.NotFound("The branch");
        }

        if (ETags.CheckIfMatch(http.Request, branch.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        branch.RemindersEnabled = request.Enabled;
        await db.SaveChangesAsync(ct);
        ETags.Write(http.Response, branch.RowVersion);
        return TypedResults.Ok(ToResponse(branch));
    }

    private static void Apply(Branch branch, IBranchDetails details)
    {
        branch.Name = details.Name.Trim();
        branch.TimeZoneId = details.TimeZoneId;
        branch.AddressLine = details.AddressLine.Trim();
        branch.City = details.City.Trim();
        branch.Postcode = details.Postcode.Trim();
        branch.Phone = details.Phone.Trim();
    }

    private static BranchResponse ToResponse(Branch b) => new(
        b.Id,
        b.Code,
        b.Name,
        b.Slug,
        b.Region.Id,
        b.Region.Code,
        b.Region.Name,
        b.Region.Currency,
        b.TimeZoneId,
        b.AddressLine,
        b.City,
        b.Postcode,
        b.Phone,
        b.IsActive,
        b.RemindersEnabled,
        ETags.ToVersion(b.RowVersion));

    private const string SlugIndex = "IX_Branches_Slug";

    private static ValidationProblem SlugTaken(string slug) =>
        ApiProblem.Validation("slug", $"Another branch already uses {slug}.");

    private static ValidationProblem CodeTaken(string code) =>
        ApiProblem.Validation("code", $"Branch code {code} is already used.");

    private static ValidationProblem NoSuchRegion() => ApiProblem.Validation("regionId", "Choose an existing region.");
}

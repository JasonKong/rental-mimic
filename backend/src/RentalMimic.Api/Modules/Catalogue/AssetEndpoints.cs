using System.ComponentModel;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Catalogue;

public sealed record AssetSummary(
    int Id,
    string AssetTag,
    int ProductId,
    string ProductSku,
    string ProductName,
    int BranchId,
    string BranchCode,
    string SerialNumber,
    AssetStatus Status);

/// <summary>
/// An asset, with its branch's region (so a client can tell who may change its status) and time
/// zone (to show times as the branch sees them).
/// </summary>
public sealed record AssetResponse(
    int Id,
    string AssetTag,
    int ProductId,
    string ProductSku,
    string ProductName,
    int BranchId,
    string BranchCode,
    string BranchName,
    int RegionId,
    string TimeZoneId,
    string SerialNumber,
    AssetStatus Status,
    DateOnly AcquiredOn,
    string Version);

public sealed record AssetStatusChangeResponse(
    int Id, AssetStatus FromStatus, AssetStatus ToStatus, string Reason, DateTimeOffset At, int By, string ByName);

/// <summary>The tag, product and branch are fixed once the asset exists.</summary>
public sealed record CreateAssetRequest(string AssetTag, int ProductId, int BranchId, string SerialNumber, DateOnly AcquiredOn);

public sealed record UpdateAssetRequest(string SerialNumber, DateOnly AcquiredOn);

public sealed record ChangeAssetStatusRequest(AssetStatus Status, string Reason);

internal static class AssetRuleExtensions
{
    public static IRuleBuilderOptions<T, string> ValidSerialNumber<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().WithMessage("Enter the serial number.")
            .MaximumLength(50).WithMessage("Use at most 50 characters.");
}

public sealed class CreateAssetRequestValidator : AbstractValidator<CreateAssetRequest>
{
    public CreateAssetRequestValidator()
    {
        RuleFor(a => a.AssetTag).Must(CatalogueRules.IsAssetTag)
            .WithMessage("Use three capital letters, a hyphen and four digits, such as EXC-0042.");
        RuleFor(a => a.ProductId).GreaterThan(0).WithMessage(AssetEndpoints.ChooseProduct);
        RuleFor(a => a.BranchId).GreaterThan(0).WithMessage(AssetEndpoints.ChooseBranch);
        RuleFor(a => a.SerialNumber).ValidSerialNumber();
    }
}

public sealed class UpdateAssetRequestValidator : AbstractValidator<UpdateAssetRequest>
{
    public UpdateAssetRequestValidator() => RuleFor(a => a.SerialNumber).ValidSerialNumber();
}

public sealed class ChangeAssetStatusRequestValidator : AbstractValidator<ChangeAssetStatusRequest>
{
    public ChangeAssetStatusRequestValidator()
    {
        RuleFor(c => c.Status).IsInEnum().WithMessage("Choose InService, UnderRepair or Retired.");
        RuleFor(c => c.Reason).NotEmpty().WithMessage("Enter a reason.")
            .MaximumLength(200).WithMessage("Use at most 200 characters.");
    }
}

public static class AssetEndpoints
{
    internal const string ChooseProduct = "Choose a product.";
    internal const string ChooseBranch = "Choose a branch.";

    public static RouteGroupBuilder MapAssets(this RouteGroupBuilder api)
    {
        var assets = api.MapGroup("/assets").WithTags("Catalogue");

        assets.MapGet("", ListAsync).WithName("ListAssets");
        assets.MapGet("/{id:int}", GetAsync).WithName("GetAsset").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);
        assets.MapGet("/{id:int}/status-changes", ListStatusChangesAsync)
            .WithName("ListAssetStatusChanges")
            .ProducesProblem(StatusCodes.Status404NotFound);
        assets.MapPost("", CreateAsync)
            .WithName("CreateAsset")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<CreateAssetRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        assets.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateAsset")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<UpdateAssetRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        assets.MapPost("/{id:int}/status", ChangeStatusAsync)
            .WithName("ChangeAssetStatus")
            .WithValidation<ChangeAssetStatusRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return api;
    }

    /// <summary>Assets by tag. <c>q</c> matches part of the tag or serial number.</summary>
    private static async Task<Ok<PagedResult<AssetSummary>>> ListAsync(
        [Description("Only assets of this product.")] int? productId,
        [Description("Only assets at this branch.")] int? branchId,
        [Description("Only assets with this status.")] AssetStatus? status,
        [Description("Part of an asset tag or serial number; case does not matter.")] string? q,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        CancellationToken ct)
    {
        var query = db.Assets().AsNoTracking();
        if (productId is { } product)
        {
            query = query.Where(a => a.ProductId == product);
        }

        if (branchId is { } branch)
        {
            query = query.Where(a => a.BranchId == branch);
        }

        if (status is { } wanted)
        {
            query = query.Where(a => a.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(a => a.AssetTag.Contains(term) || a.SerialNumber.Contains(term));
        }

        var rows =
            from a in query
            join b in db.Set<Branch>() on a.BranchId equals b.Id
            orderby a.AssetTag
            select new AssetSummary(a.Id, a.AssetTag, a.ProductId, a.Product.Sku, a.Product.Name, a.BranchId, b.Code, a.SerialNumber, a.Status);
        return TypedResults.Ok(await rows.ToPagedResultAsync(page, pageSize, ct));
    }

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        var loaded = await LoadAsync(db, id, ct);
        if (loaded is null)
        {
            return NotFound();
        }

        ETags.Write(response, loaded.Asset.RowVersion);
        return TypedResults.Ok(ToResponse(loaded));
    }

    /// <summary>The asset's status history, newest first.</summary>
    private static async Task<Results<Ok<List<AssetStatusChangeResponse>>, ProblemHttpResult>> ListStatusChangesAsync(
        int id, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Assets().AnyAsync(a => a.Id == id, ct))
        {
            return NotFound();
        }

        var changes =
            from c in db.AssetStatusChanges()
            join u in db.Users on c.By equals u.Id
            where c.AssetId == id
            orderby c.At descending, c.Id descending
            select new AssetStatusChangeResponse(c.Id, c.FromStatus, c.ToStatus, c.Reason, c.At, c.By, u.DisplayName);
        return TypedResults.Ok(await changes.ToListAsync(ct));
    }

    /// <summary>A new asset is in service. It cannot have been acquired after today in its branch's time zone.</summary>
    private static async Task<Results<Created<AssetResponse>, ValidationProblem>> CreateAsync(
        CreateAssetRequest request, AppDbContext db, TimeProvider time, HttpResponse response, CancellationToken ct)
    {
        if (await db.Assets().AnyAsync(a => a.AssetTag == request.AssetTag, ct))
        {
            return TagTaken(request.AssetTag);
        }

        var product = await db.Products().SingleOrDefaultAsync(p => p.Id == request.ProductId, ct);
        if (product is null)
        {
            return ApiProblem.Validation("productId", ChooseProduct);
        }

        var branch = await db.Set<Branch>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == request.BranchId, ct);
        if (branch is null)
        {
            return ApiProblem.Validation("branchId", ChooseBranch);
        }

        if (InTheFuture(request.AcquiredOn, branch, time))
        {
            return AcquiredInTheFuture();
        }

        var asset = new Asset
        {
            AssetTag = request.AssetTag,
            Product = product,
            BranchId = branch.Id,
            SerialNumber = request.SerialNumber.Trim(),
            AcquiredOn = request.AcquiredOn,
            Status = AssetStatus.InService,
        };
        db.Add(asset);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return TagTaken(request.AssetTag);
        }

        ETags.Write(response, asset.RowVersion);
        return TypedResults.Created($"/api/assets/{asset.Id}", ToResponse(new LoadedAsset(asset, branch)));
    }

    /// <summary>Corrects the serial number and acquisition date; needs <c>If-Match</c>.</summary>
    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        int id, UpdateAssetRequest request, AppDbContext db, TimeProvider time, HttpContext http, CancellationToken ct)
    {
        var loaded = await LoadAsync(db, id, ct);
        if (loaded is null)
        {
            return NotFound();
        }

        if (ETags.CheckIfMatch(http.Request, loaded.Asset.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        if (InTheFuture(request.AcquiredOn, loaded.Branch, time))
        {
            return AcquiredInTheFuture();
        }

        loaded.Asset.SerialNumber = request.SerialNumber.Trim();
        loaded.Asset.AcquiredOn = request.AcquiredOn;
        await db.SaveChangesAsync(ct);

        ETags.Write(http.Response, loaded.Asset.RowVersion);
        return TypedResults.Ok(ToResponse(loaded));
    }

    /// <summary>
    /// Moves the asset to another status and records the change, in one save. Admins may change
    /// any asset; region managers the assets of their region's branches. <c>Retired</c> is final.
    /// </summary>
    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult, ValidationProblem>> ChangeStatusAsync(
        int id,
        ChangeAssetStatusRequest request,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        ICurrentUser currentUser,
        TimeProvider time,
        HttpContext http,
        CancellationToken ct)
    {
        var loaded = await LoadAsync(db, id, ct);
        if (loaded is null)
        {
            return NotFound();
        }

        var (asset, branch) = loaded;
        if (!await authorization.IsAllowedAsync(user, new BranchRef(branch.Id, branch.RegionId), Policies.ManageBranch))
        {
            return ApiProblem.Forbidden("Only an admin or the region manager of the asset's branch can change its status.");
        }

        if (ETags.CheckIfMatch(http.Request, asset.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        switch (CatalogueRules.CheckStatusChange(asset.Status, request.Status))
        {
            case StatusChangeCheck.Final:
                return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "A retired asset stays retired.");
            case StatusChangeCheck.UseRepairs:
                return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "A unit goes under repair and comes back through its repair.");
            case StatusChangeCheck.Unchanged:
                return ApiProblem.Validation("status", $"The asset is already {Describe(asset.Status)}.");
        }

        db.Add(new AssetStatusChange
        {
            AssetId = asset.Id,
            FromStatus = asset.Status,
            ToStatus = request.Status,
            Reason = request.Reason.Trim(),
            At = time.GetUtcNow(),
            By = currentUser.UserId ?? throw new InvalidOperationException("A status change needs a signed-in user."),
        });
        asset.Status = request.Status;
        await db.SaveChangesAsync(ct);

        ETags.Write(http.Response, asset.RowVersion);
        return TypedResults.Ok(ToResponse(loaded));
    }

    private sealed record LoadedAsset(Asset Asset, Branch Branch);

    /// <summary>
    /// The tracked asset with its product, and its branch. The branch belongs to the Branches
    /// module, so it is read without tracking and never changed here.
    /// </summary>
    private static async Task<LoadedAsset?> LoadAsync(AppDbContext db, int id, CancellationToken ct)
    {
        var asset = await db.Assets().Include(a => a.Product).SingleOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null)
        {
            return null;
        }

        var branch = await db.Set<Branch>().AsNoTracking().SingleAsync(b => b.Id == asset.BranchId, ct);
        return new LoadedAsset(asset, branch);
    }

    private static bool InTheFuture(DateOnly acquiredOn, Branch branch, TimeProvider time) =>
        acquiredOn > BranchRules.LocalDate(time.GetUtcNow(), branch.TimeZoneId);

    private static string Describe(AssetStatus status) => status switch
    {
        AssetStatus.InService => "in service",
        AssetStatus.UnderRepair => "under repair",
        _ => "retired",
    };

    private static AssetResponse ToResponse(LoadedAsset loaded)
    {
        var (a, b) = loaded;
        return new AssetResponse(
            a.Id,
            a.AssetTag,
            a.ProductId,
            a.Product.Sku,
            a.Product.Name,
            b.Id,
            b.Code,
            b.Name,
            b.RegionId,
            b.TimeZoneId,
            a.SerialNumber,
            a.Status,
            a.AcquiredOn,
            ETags.ToVersion(a.RowVersion));
    }

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The asset");

    private static ValidationProblem TagTaken(string tag) => ApiProblem.Validation("assetTag", $"Asset tag {tag} is already used.");

    private static ValidationProblem AcquiredInTheFuture() =>
        ApiProblem.Validation("acquiredOn", "The date cannot be after today at the asset's branch.");
}

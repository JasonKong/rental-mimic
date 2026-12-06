using System.Linq.Expressions;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Branches;

public sealed record RegionResponse(int Id, string Code, string Name, Currency Currency, decimal TaxRate, int BranchCount);

public sealed record CreateRegionRequest(string Code, string Name, Currency Currency, decimal TaxRate);

public sealed record UpdateRegionRequest(string Name, Currency Currency, decimal TaxRate);

public sealed class CreateRegionRequestValidator : AbstractValidator<CreateRegionRequest>
{
    public CreateRegionRequestValidator()
    {
        RuleFor(r => r.Code).Must(BranchRules.IsRegionCode).WithMessage("Use three capital letters, such as NTH.");
        RuleFor(r => r.Name).ValidRegionName();
        RuleFor(r => r.Currency).IsInEnum().WithMessage("Choose NZD or AUD.");
        RuleFor(r => r.TaxRate).ValidTaxRate();
    }
}

public sealed class UpdateRegionRequestValidator : AbstractValidator<UpdateRegionRequest>
{
    public UpdateRegionRequestValidator()
    {
        RuleFor(r => r.Name).ValidRegionName();
        RuleFor(r => r.Currency).IsInEnum().WithMessage("Choose NZD or AUD.");
        RuleFor(r => r.TaxRate).ValidTaxRate();
    }
}

internal static class RegionRuleExtensions
{
    public static IRuleBuilderOptions<T, string> ValidRegionName<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().WithMessage("Enter a name.")
            .MaximumLength(100).WithMessage("Use at most 100 characters.");

    public static IRuleBuilderOptions<T, decimal> ValidTaxRate<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.InclusiveBetween(0m, 0.9999m).WithMessage("Enter a rate from 0 to 0.9999, such as 0.15 for 15 %.")
            .PrecisionScale(5, 4, ignoreTrailingZeros: true).WithMessage("Use at most four decimal places.");
}

public static class RegionEndpoints
{
    public static RouteGroupBuilder MapRegions(this RouteGroupBuilder api)
    {
        var regions = api.MapGroup("/regions").WithTags("Regions");

        regions.MapGet("", ListAsync).WithName("ListRegions");
        regions.MapGet("/{id:int}", GetAsync).WithName("GetRegion").ProducesProblem(StatusCodes.Status404NotFound);
        regions.MapPost("", CreateAsync)
            .WithName("CreateRegion")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<CreateRegionRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        regions.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateRegion")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<UpdateRegionRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    private static readonly Expression<Func<Region, RegionResponse>> ToResponse =
        r => new RegionResponse(r.Id, r.Code, r.Name, r.Currency, r.TaxRate, r.Branches.Count);

    private static async Task<Ok<List<RegionResponse>>> ListAsync(AppDbContext db, CancellationToken ct) =>
        TypedResults.Ok(await db.Regions().OrderBy(r => r.Code).Select(ToResponse).ToListAsync(ct));

    private static async Task<Results<Ok<RegionResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, CancellationToken ct)
    {
        var region = await db.Regions().Where(r => r.Id == id).Select(ToResponse).SingleOrDefaultAsync(ct);
        return region is null ? ApiProblem.NotFound("The region") : TypedResults.Ok(region);
    }

    private static async Task<Results<Created<RegionResponse>, ValidationProblem>> CreateAsync(
        CreateRegionRequest request, AppDbContext db, CancellationToken ct)
    {
        if (await db.Regions().AnyAsync(r => r.Code == request.Code, ct))
        {
            return CodeTaken(request.Code);
        }

        var region = new Region
        {
            Code = request.Code,
            Name = request.Name.Trim(),
            Currency = request.Currency,
            TaxRate = request.TaxRate,
        };
        db.Add(region);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return CodeTaken(request.Code);
        }

        return TypedResults.Created(
            $"/api/regions/{region.Id}",
            new RegionResponse(region.Id, region.Code, region.Name, region.Currency, region.TaxRate, 0));
    }

    private static async Task<Results<Ok<RegionResponse>, ProblemHttpResult>> UpdateAsync(
        int id, UpdateRegionRequest request, AppDbContext db, CancellationToken ct)
    {
        var region = await db.Regions().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (region is null)
        {
            return ApiProblem.NotFound("The region");
        }

        region.Name = request.Name.Trim();
        region.Currency = request.Currency;
        region.TaxRate = request.TaxRate;
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(await db.Regions().Where(r => r.Id == id).Select(ToResponse).SingleAsync(ct));
    }

    private static ValidationProblem CodeTaken(string code) =>
        ApiProblem.Validation("code", $"Region code {code} is already used.");
}

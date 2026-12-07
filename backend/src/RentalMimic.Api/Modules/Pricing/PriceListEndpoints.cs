using System.Globalization;
using System.Linq.Expressions;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Pricing;

public sealed record PriceListSummary(
    int Id, string Name, int? RegionId, string? RegionName, Currency Currency, DateOnly ValidFrom, int RateCount);

/// <summary>One product's rates as amount strings, such as <c>"180.00"</c>, in the list's currency.</summary>
public sealed record ProductRates(
    string? HalfDayRate, string DayRate, string WeekRate, string MonthRate, string MinimumCharge, string? WeekendRate, string? LongTermRate);

/// <summary>
/// A row of the price list editor: every active product, and every inactive one that still has
/// rates in this list. <c>Rates</c> is null for a product the list does not price.
/// </summary>
public sealed record PriceListRow(
    int ProductId, string Sku, string ProductName, string CategoryName, bool ProductIsActive, ProductRates? Rates);

public sealed record PriceListResponse(
    int Id,
    string Name,
    int? RegionId,
    string? RegionName,
    Currency Currency,
    DateOnly ValidFrom,
    IReadOnlyList<PriceListRow> Rows,
    string Version);

/// <summary>The fields every price list request has.</summary>
public interface IPriceListDetails
{
    string Name { get; }

    DateOnly ValidFrom { get; }
}

/// <summary>A new, empty price list. Leave out <c>regionId</c> for a default list.</summary>
public sealed record CreatePriceListRequest(string Name, Currency Currency, DateOnly ValidFrom, int? RegionId = null)
    : IPriceListDetails;

/// <summary>A list's name and start date; its region and currency stay as they are.</summary>
public sealed record UpdatePriceListRequest(string Name, DateOnly ValidFrom) : IPriceListDetails;

/// <summary>A new version of a list, with all its rates, starting after the list it copies.</summary>
public sealed record CopyPriceListRequest(string Name, DateOnly ValidFrom) : IPriceListDetails;

/// <summary>
/// One product's rates, as amount strings in whole cents. Leave out <c>halfDayRate</c>,
/// <c>weekendRate</c> or <c>longTermRate</c> for none.
/// </summary>
public sealed record PriceRateInput(
    int ProductId,
    string DayRate,
    string WeekRate,
    string MonthRate,
    string MinimumCharge,
    string? HalfDayRate = null,
    string? WeekendRate = null,
    string? LongTermRate = null);

/// <summary>Every rate of a list at once: products left out lose their rates.</summary>
public sealed record UpdatePriceRatesRequest(IReadOnlyList<PriceRateInput> Rates);

public static class PriceListRules
{
    public static readonly DateOnly EarliestValidFrom = new(2000, 1, 1);
    public static readonly DateOnly LatestValidFrom = new(2099, 12, 31);
    public const int MaxRates = 2000;
}

internal sealed class PriceListDetailsValidator : AbstractValidator<IPriceListDetails>
{
    public PriceListDetailsValidator()
    {
        RuleFor(l => l.Name).NotEmpty().WithMessage("Enter a name.")
            .MaximumLength(100).WithMessage("Use at most 100 characters.");
        RuleFor(l => l.ValidFrom).InclusiveBetween(PriceListRules.EarliestValidFrom, PriceListRules.LatestValidFrom)
            .WithMessage("Use a date from 2000 to 2099.");
    }
}

public sealed class CreatePriceListRequestValidator : AbstractValidator<CreatePriceListRequest>
{
    public CreatePriceListRequestValidator()
    {
        Include(new PriceListDetailsValidator());
        RuleFor(l => l.Currency).IsInEnum().WithMessage("Choose NZD or AUD.");
        RuleFor(l => l.RegionId).GreaterThan(0).When(l => l.RegionId is not null).WithMessage("Choose a region.");
    }
}

public sealed class UpdatePriceListRequestValidator : AbstractValidator<UpdatePriceListRequest>
{
    public UpdatePriceListRequestValidator() => Include(new PriceListDetailsValidator());
}

public sealed class CopyPriceListRequestValidator : AbstractValidator<CopyPriceListRequest>
{
    public CopyPriceListRequestValidator() => Include(new PriceListDetailsValidator());
}

public sealed class UpdatePriceRatesRequestValidator : AbstractValidator<UpdatePriceRatesRequest>
{
    public UpdatePriceRatesRequestValidator()
    {
        RuleFor(r => r.Rates).Must(rates => rates.Count <= PriceListRules.MaxRates)
            .WithMessage($"Send at most {PriceListRules.MaxRates:N0} products.");
        RuleForEach(r => r.Rates).SetValidator(new PriceRateInputValidator());
    }
}

internal sealed class PriceRateInputValidator : AbstractValidator<PriceRateInput>
{
    public PriceRateInputValidator()
    {
        RuleFor(r => r.ProductId).GreaterThan(0).WithMessage("Choose a product.");
        Amount(r => r.DayRate, aboveZero: true);
        Amount(r => r.WeekRate, aboveZero: true);
        Amount(r => r.MonthRate, aboveZero: true);
        Amount(r => r.MinimumCharge, aboveZero: false);
        RuleFor(r => r.HalfDayRate).Cascade(CascadeMode.Stop)
            .Must(text => Amounts.TryParse(text, out _)).WithMessage(Amounts.Example)
            .Must(text => Amounts.ParseOrNull(text) > 0).WithMessage("Use an amount above 0, or leave it empty.")
            .Must((rate, text) => Amounts.ParseOrNull(rate.DayRate) is not { } day || Amounts.ParseOrNull(text) <= day)
            .WithMessage("A half day costs no more than a day.")
            .When(r => !string.IsNullOrWhiteSpace(r.HalfDayRate));
        RuleFor(r => r.WeekendRate).Cascade(CascadeMode.Stop)
            .Must(text => Amounts.TryParse(text, out _)).WithMessage(Amounts.Example)
            .Must((rate, text) => Amounts.ParseOrNull(rate.DayRate) is not { } day || Amounts.ParseOrNull(text) >= day)
            .WithMessage("A weekend costs at least a day.")
            .When(r => !string.IsNullOrWhiteSpace(r.WeekendRate));
        RuleFor(r => r.LongTermRate).Cascade(CascadeMode.Stop)
            .Must(text => Amounts.TryParse(text, out _)).WithMessage(Amounts.Example)
            .Must(text => Amounts.ParseOrNull(text) > 0).WithMessage("Use an amount above 0, or leave it empty.")
            .Must((rate, text) => Amounts.ParseOrNull(rate.MonthRate) is not { } month || Amounts.ParseOrNull(text) <= month)
            .WithMessage("A long-term month costs no more than a month.")
            .When(r => !string.IsNullOrWhiteSpace(r.LongTermRate));
    }

    private void Amount(Expression<Func<PriceRateInput, string>> field, bool aboveZero)
    {
        var rule = RuleFor(field).Cascade(CascadeMode.Stop)
            .Must(text => !string.IsNullOrWhiteSpace(text)).WithMessage("Enter an amount.")
            .Must(text => Amounts.TryParse(text, out _)).WithMessage(Amounts.Example);
        if (aboveZero)
        {
            rule.Must(text => Amounts.ParseOrNull(text) > 0).WithMessage("Use an amount above 0.");
        }
    }
}

/// <summary>
/// Price lists belong to the whole company: every signed-in user reads them, and only admins
/// change them. A list is versioned by date: a new version is a copy with a later
/// <c>validFrom</c>, so quotes and orders priced from the old one can still be explained.
/// </summary>
public static class PriceListEndpoints
{
    public static RouteGroupBuilder MapPriceLists(this RouteGroupBuilder api)
    {
        var lists = api.MapGroup("/price-lists").WithTags("Pricing");

        lists.MapGet("", ListAsync).WithName("ListPriceLists");
        lists.MapGet("/{id:int}", GetAsync).WithName("GetPriceList").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);
        lists.MapPost("", CreateAsync)
            .WithName("CreatePriceList")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<CreatePriceListRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        lists.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdatePriceList")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<UpdatePriceListRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        lists.MapPut("/{id:int}/rates", UpdateRatesAsync)
            .WithName("UpdatePriceRates")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<UpdatePriceRatesRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        lists.MapPost("/{id:int}/copy", CopyAsync)
            .WithName("CopyPriceList")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<CopyPriceListRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    /// <summary>Default lists first, then by region name; newest version first within each.</summary>
    private static async Task<Ok<List<PriceListSummary>>> ListAsync(AppDbContext db, CancellationToken ct) =>
        TypedResults.Ok(await db.PriceLists().AsNoTracking()
            .OrderBy(l => l.RegionId == null ? 0 : 1)
            .ThenBy(l => l.Region!.Name)
            .ThenByDescending(l => l.ValidFrom)
            .Select(l => new PriceListSummary(
                l.Id, l.Name, l.RegionId, l.Region != null ? l.Region.Name : null, l.Currency, l.ValidFrom, l.Rates.Count))
            .ToListAsync(ct));

    private static async Task<Results<Ok<PriceListResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        var list = await db.PriceLists().AsNoTracking().Include(l => l.Region).SingleOrDefaultAsync(l => l.Id == id, ct);
        if (list is null)
        {
            return NotFound();
        }

        ETags.Write(response, list.RowVersion);
        return TypedResults.Ok(await ToResponseAsync(db, list, ct));
    }

    private static async Task<Results<Created<PriceListResponse>, ValidationProblem>> CreateAsync(
        CreatePriceListRequest request, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        Region? region = null;
        if (request.RegionId is { } regionId)
        {
            region = await db.Regions().SingleOrDefaultAsync(r => r.Id == regionId, ct);
            if (region is null)
            {
                return ApiProblem.Validation("regionId", "Choose a region.");
            }

            if (region.Currency != request.Currency)
            {
                return ApiProblem.Validation("currency", $"Use the region's currency, {region.Currency}.");
            }
        }

        if (await StartsOnAsync(db, request.RegionId, request.ValidFrom, exceptId: null, ct))
        {
            return DateTaken(request.RegionId);
        }

        var list = new PriceList
        {
            Name = request.Name.Trim(),
            RegionId = request.RegionId,
            Region = region,
            Currency = request.Currency,
            ValidFrom = request.ValidFrom,
        };
        db.Add(list);
        if (await TrySaveAsync(db, ct) is false)
        {
            return DateTaken(request.RegionId);
        }

        ETags.Write(response, list.RowVersion);
        return TypedResults.Created($"/api/price-lists/{list.Id}", await ToResponseAsync(db, list, ct));
    }

    /// <summary>Needs <c>If-Match</c>. The region and currency cannot change.</summary>
    private static async Task<Results<Ok<PriceListResponse>, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        int id, UpdatePriceListRequest request, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var list = await db.PriceLists().Include(l => l.Region).SingleOrDefaultAsync(l => l.Id == id, ct);
        if (list is null)
        {
            return NotFound();
        }

        if (ETags.CheckIfMatch(http.Request, list.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        if (request.ValidFrom != list.ValidFrom && await StartsOnAsync(db, list.RegionId, request.ValidFrom, list.Id, ct))
        {
            return DateTaken(list.RegionId);
        }

        list.Name = request.Name.Trim();
        list.ValidFrom = request.ValidFrom;
        if (await TrySaveAsync(db, ct) is false)
        {
            return DateTaken(list.RegionId);
        }

        ETags.Write(http.Response, list.RowVersion);
        return TypedResults.Ok(await ToResponseAsync(db, list, ct));
    }

    /// <summary>
    /// Needs <c>If-Match</c>. Replaces every rate of the list: products left out lose theirs.
    /// The list's version changes with its rates.
    /// </summary>
    private static async Task<Results<Ok<PriceListResponse>, ProblemHttpResult, ValidationProblem>> UpdateRatesAsync(
        int id, UpdatePriceRatesRequest request, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var list = await db.PriceLists().Include(l => l.Region).Include(l => l.Rates).SingleOrDefaultAsync(l => l.Id == id, ct);
        if (list is null)
        {
            return NotFound();
        }

        if (ETags.CheckIfMatch(http.Request, list.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        var productIds = request.Rates.Select(r => r.ProductId).Distinct().ToList();
        var known = (await db.Products().Where(p => productIds.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        var errors = new Dictionary<string, string[]>();
        var seen = new HashSet<int>();
        for (var i = 0; i < request.Rates.Count; i++)
        {
            var productId = request.Rates[i].ProductId;
            if (!known.Contains(productId))
            {
                errors[$"rates[{i}].productId"] = ["This product does not exist."];
            }
            else if (!seen.Add(productId))
            {
                errors[$"rates[{i}].productId"] = ["This product is already listed."];
            }
        }

        if (errors.Count > 0)
        {
            return ApiProblem.Validation(errors);
        }

        var current = list.Rates.ToDictionary(r => r.ProductId);
        foreach (var input in request.Rates)
        {
            if (!current.Remove(input.ProductId, out var rate))
            {
                rate = new PriceRate { ProductId = input.ProductId };
                list.Rates.Add(rate);
            }

            rate.HalfDayRate = Amounts.ParseOrNull(input.HalfDayRate);
            rate.WeekendRate = Amounts.ParseOrNull(input.WeekendRate);
            rate.LongTermRate = Amounts.ParseOrNull(input.LongTermRate);
            rate.DayRate = Amounts.ParseOrNull(input.DayRate)!.Value;
            rate.WeekRate = Amounts.ParseOrNull(input.WeekRate)!.Value;
            rate.MonthRate = Amounts.ParseOrNull(input.MonthRate)!.Value;
            rate.MinimumCharge = Amounts.ParseOrNull(input.MinimumCharge)!.Value;
        }

        foreach (var removed in current.Values)
        {
            list.Rates.Remove(removed);
        }

        // Rates live in their own table; touching the list gives it a new version and its audit columns.
        db.Entry(list).Property(l => l.Name).IsModified = true;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            // Another save of the same list's rates got there first.
            return ApiProblem.StaleVersion();
        }

        ETags.Write(http.Response, list.RowVersion);
        return TypedResults.Ok(await ToResponseAsync(db, list, ct));
    }

    /// <summary>Starts a new version of a list: the same region, currency and rates, from a later date.</summary>
    private static async Task<Results<Created<PriceListResponse>, ProblemHttpResult, ValidationProblem>> CopyAsync(
        int id, CopyPriceListRequest request, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        var source = await db.PriceLists().AsNoTracking().Include(l => l.Rates).SingleOrDefaultAsync(l => l.Id == id, ct);
        if (source is null)
        {
            return NotFound();
        }

        if (request.ValidFrom <= source.ValidFrom)
        {
            return ApiProblem.Validation(
                "validFrom", $"Use a date after {source.ValidFrom.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}, when the list it copies starts.");
        }

        if (await StartsOnAsync(db, source.RegionId, request.ValidFrom, exceptId: null, ct))
        {
            return DateTaken(source.RegionId);
        }

        var copy = new PriceList
        {
            Name = request.Name.Trim(),
            RegionId = source.RegionId,
            Currency = source.Currency,
            ValidFrom = request.ValidFrom,
        };
        copy.Rates.AddRange(source.Rates.Select(r => new PriceRate
        {
            ProductId = r.ProductId,
            HalfDayRate = r.HalfDayRate,
            WeekendRate = r.WeekendRate,
            LongTermRate = r.LongTermRate,
            DayRate = r.DayRate,
            WeekRate = r.WeekRate,
            MonthRate = r.MonthRate,
            MinimumCharge = r.MinimumCharge,
        }));
        db.Add(copy);
        if (await TrySaveAsync(db, ct) is false)
        {
            return DateTaken(source.RegionId);
        }

        await db.Entry(copy).Reference(l => l.Region).LoadAsync(ct);
        ETags.Write(response, copy.RowVersion);
        return TypedResults.Created($"/api/price-lists/{copy.Id}", await ToResponseAsync(db, copy, ct));
    }

    private static Task<bool> StartsOnAsync(AppDbContext db, int? regionId, DateOnly validFrom, int? exceptId, CancellationToken ct) =>
        db.PriceLists().AnyAsync(l => l.RegionId == regionId && l.ValidFrom == validFrom && l.Id != exceptId, ct);

    /// <summary>False when the save broke the unique index on region and start date.</summary>
    private static async Task<bool> TrySaveAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return false;
        }
    }

    private static ValidationProblem DateTaken(int? regionId) => ApiProblem.Validation(
        "validFrom",
        regionId is null ? "Another default list starts on this date." : "Another list for this region starts on this date.");

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The price list");

    private static async Task<PriceListResponse> ToResponseAsync(AppDbContext db, PriceList list, CancellationToken ct)
    {
        var rates = await db.PriceRates().AsNoTracking().Where(r => r.PriceListId == list.Id).ToDictionaryAsync(r => r.ProductId, ct);
        var products = await db.Products().AsNoTracking()
            .Where(p => p.IsActive || db.PriceRates().Any(r => r.PriceListId == list.Id && r.ProductId == p.Id))
            .OrderBy(p => p.Sku)
            .Select(p => new { p.Id, p.Sku, p.Name, CategoryName = p.Category.Name, p.IsActive })
            .ToListAsync(ct);

        var rows = products
            .Select(p => new PriceListRow(
                p.Id, p.Sku, p.Name, p.CategoryName, p.IsActive, rates.TryGetValue(p.Id, out var rate) ? ToRates(rate) : null))
            .ToList();
        return new PriceListResponse(
            list.Id, list.Name, list.RegionId, list.Region?.Name, list.Currency, list.ValidFrom, rows, ETags.ToVersion(list.RowVersion));
    }

    private static ProductRates ToRates(PriceRate rate) => new(
        rate.HalfDayRate is { } halfDay ? Amounts.Format(halfDay) : null,
        Amounts.Format(rate.DayRate),
        Amounts.Format(rate.WeekRate),
        Amounts.Format(rate.MonthRate),
        Amounts.Format(rate.MinimumCharge),
        rate.WeekendRate is { } weekend ? Amounts.Format(weekend) : null,
        rate.LongTermRate is { } longTerm ? Amounts.Format(longTerm) : null);
}

using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>How many units are free, as the public sees it: never a count.</summary>
public enum PublicAvailabilityBand
{
    Available,
    Few,
    None,
}

/// <summary>The design's M13 band rule. Pure.</summary>
public static class AvailabilityBand
{
    /// <summary>How many units beyond those asked for must be free for <see cref="PublicAvailabilityBand.Available"/>.</summary>
    public const int Spare = 2;

    /// <summary>
    /// <see cref="PublicAvailabilityBand.None"/> when fewer units are free than were asked for,
    /// <see cref="PublicAvailabilityBand.Few"/> when fewer than <see cref="Spare"/> more are free,
    /// <see cref="PublicAvailabilityBand.Available"/> otherwise.
    /// </summary>
    public static PublicAvailabilityBand Of(int free, int quantity) =>
        free < quantity ? PublicAvailabilityBand.None
        : free < quantity + Spare ? PublicAvailabilityBand.Few
        : PublicAvailabilityBand.Available;
}

/// <summary>
/// The list price of the units for the period: the branch's price list, with no customer's
/// discount or own list. <c>subtotal</c> is before tax.
/// </summary>
public sealed record PublicPrice(Currency Currency, bool IsHalfDay, int ChargeableDays, Money Subtotal, decimal TaxRate, Money Tax, Money Total);

/// <summary>
/// Whether the units can be had at the branch for the period, and their list price, or none when
/// the branch's price list has no rate for the product. The times are instants at the branch's offset.
/// </summary>
public sealed record PublicAvailability(
    string Branch, string Product, int Quantity, DateTimeOffset From, DateTimeOffset To, PublicAvailabilityBand Band, PublicPrice? Price);

/// <summary>One product's band for one unit at a branch over a period, and its list price.</summary>
public sealed record PublicProductAvailability(string Product, PublicAvailabilityBand Band, PublicPrice? Price);

/// <summary>Availability and list prices for anyone (M13), by the branch's and the product's slugs.</summary>
public static class PublicAvailabilityEndpoints
{
    public const int MaxQuantity = HoldRules.MaxQuantity;

    /// <summary>A period's errors are keyed by the query's names, and its start is the pickup.</summary>
    internal static readonly PeriodFields Fields = new("from", "to", "pickup");

    public static RouteGroupBuilder MapPublicAvailability(this RouteGroupBuilder publicApi)
    {
        publicApi.MapGet("/availability", GetAsync).WithName("GetPublicAvailability");
        publicApi.MapGet("/availability/products", ListAsync).WithName("ListPublicProductAvailability");
        publicApi.MapGet("/availability/search", SearchAsync).WithName("SearchPublicAvailableProducts");
        return publicApi;
    }

    /// <summary>
    /// The band and the list price for <paramref name="quantity"/> units. The period follows an
    /// order's rules: no earlier than now, at most 365 days ahead and long, and within the
    /// branch's opening hours at both ends. Never cached.
    /// </summary>
    private static async Task<Results<Ok<PublicAvailability>, ValidationProblem>> GetAsync(
        [Description("The branch's slug.")] string branch,
        [Description("The product's slug.")] string product,
        [Description("How many units, 1 to 20.")] int quantity,
        [Description("The pickup, in the branch's local time without an offset, such as 2027-03-01T08:00.")] DateTime from,
        [Description("The return, in the branch's local time without an offset.")] DateTime to,
        HttpResponse response,
        AppDbContext db,
        IAvailabilityService availability,
        IPricingService pricing,
        IBranchCalendar calendar,
        TimeProvider time,
        CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        var errors = new Dictionary<string, string[]>();
        var branchRow = await db.Branches().AsNoTracking()
            .Where(b => b.Slug == branch && b.IsActive)
            .Select(b => new { b.Id, b.Slug, b.TimeZoneId })
            .SingleOrDefaultAsync(ct);
        var productRow = await db.Products().AsNoTracking()
            .Where(p => p.Slug == product && p.IsActive)
            .Select(p => new { p.Id, p.Slug })
            .SingleOrDefaultAsync(ct);
        if (branchRow is null)
        {
            errors["branch"] = ["Choose a branch."];
        }

        if (productRow is null)
        {
            errors["product"] = ["Choose a product."];
        }

        if (quantity is < 1 or > MaxQuantity)
        {
            errors["quantity"] = [$"Ask for 1 to {MaxQuantity} units."];
        }

        if (errors.Count > 0 || branchRow is null || productRow is null)
        {
            return ApiProblem.Validation(errors);
        }

        // The counts check the times' form, their order and the longest period first.
        var now = time.GetUtcNow();
        var counts = await availability.CountAsync(new AvailabilityQuery(branchRow.Id, productRow.Id, from, to), errors, ct);
        if (counts is null)
        {
            return ApiProblem.Validation(errors);
        }

        var (period, periodErrors) = await BookingPeriod.CheckAsync(branchRow.Id, branchRow.TimeZoneId, from, to, Fields, now, calendar, ct);
        if (period is null)
        {
            return ApiProblem.Validation(periodErrors);
        }

        var quote = await pricing.QuoteAsync(new QuoteQuery(branchRow.Id, from, to, [new(productRow.Id, quantity)]), ct);
        PublicPrice? price = null;
        switch (quote)
        {
            case QuoteResult.Priced priced:
                price = ToPrice(priced.Quote);
                break;
            case QuoteResult.Invalid invalid:
                return ApiProblem.Validation(invalid.Errors);
        }

        return TypedResults.Ok(new PublicAvailability(
            branchRow.Slug,
            productRow.Slug,
            quantity,
            counts.From,
            counts.To,
            AvailabilityBand.Of(counts.Free, quantity),
            price));
    }

    /// <summary>
    /// The list form of <see cref="GetAsync"/> (M18) for a page of products: for each product asked
    /// for (up to 50 slugs; unknown or inactive ones are left out), the band for one unit and the
    /// list price of one unit for the period, in the order asked. The period follows the same
    /// rules, with the same field errors. Never cached.
    /// </summary>
    private static async Task<Results<Ok<List<PublicProductAvailability>>, ValidationProblem>> ListAsync(
        [Description("The branch's slug.")] string branch,
        [Description("Product slugs, repeated: up to 50.")] string[]? product,
        [Description("The pickup, in the branch's local time without an offset, such as 2027-03-01T08:00.")] DateTime from,
        [Description("The return, in the branch's local time without an offset.")] DateTime to,
        HttpResponse response,
        AppDbContext db,
        IAvailabilityService availability,
        IPricingService pricing,
        IBranchCalendar calendar,
        TimeProvider time,
        CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        var errors = new Dictionary<string, string[]>();
        var slugs = (product ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (slugs.Count > PublicRateEndpoints.MaxProducts)
        {
            errors["product"] = [$"Ask for at most {PublicRateEndpoints.MaxProducts} products."];
        }

        var branchRow = await db.Branches().AsNoTracking()
            .Where(b => b.Slug == branch && b.IsActive)
            .Select(b => new { b.Id, b.TimeZoneId })
            .SingleOrDefaultAsync(ct);
        if (branchRow is null)
        {
            errors["branch"] = ["Choose a branch."];
        }

        if (errors.Count > 0 || branchRow is null)
        {
            return ApiProblem.Validation(errors);
        }

        var products = await db.Products().AsNoTracking()
            .Where(p => p.IsActive && slugs.Contains(p.Slug))
            .Select(p => new { p.Id, p.Slug })
            .ToListAsync(ct);
        var ids = products.Select(p => p.Id).ToList();
        var free = await availability.FreeCountsAsync(branchRow.Id, ids, from, to, errors, ct);
        if (free is null)
        {
            return ApiProblem.Validation(errors);
        }

        var (period, periodErrors) = await BookingPeriod.CheckAsync(branchRow.Id, branchRow.TimeZoneId, from, to, Fields, time.GetUtcNow(), calendar, ct);
        if (period is null)
        {
            return ApiProblem.Validation(periodErrors);
        }

        var priced = await pricing.ListPricesAsync(new ListPriceQuery(branchRow.Id, from, to, ids), ct);
        if (priced.Errors is not null)
        {
            return ApiProblem.Validation(priced.Errors);
        }

        var answer = new List<PublicProductAvailability>();
        foreach (var slug in slugs)
        {
            var row = products.SingleOrDefault(p => p.Slug == slug);
            if (row is null)
            {
                continue;
            }

            answer.Add(new PublicProductAvailability(
                row.Slug,
                AvailabilityBand.Of(free.GetValueOrDefault(row.Id), 1),
                priced.Quotes.TryGetValue(row.Id, out var quote) ? ToPrice(quote) : null));
        }

        return TypedResults.Ok(answer);
    }

    /// <summary>
    /// The products of a category or a search that have at least one unit free at the branch for
    /// the period (M22), in the catalogue's order, paged after filtering. The period follows
    /// <see cref="GetAsync"/>'s rules, with the same field errors. Never cached.
    /// </summary>
    private static async Task<Results<Ok<PagedResult<PublicProductSummary>>, ValidationProblem>> SearchAsync(
        [Description("The branch's slug.")] string branch,
        [Description("The pickup, in the branch's local time without an offset, such as 2027-03-01T08:00.")] DateTime from,
        [Description("The return, in the branch's local time without an offset.")] DateTime to,
        string? category,
        string? q,
        int? page,
        int? pageSize,
        HttpResponse response,
        AppDbContext db,
        IAvailabilityService availability,
        IBranchCalendar calendar,
        TimeProvider time,
        CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        var errors = new Dictionary<string, string[]>();
        var branchRow = await db.Branches().AsNoTracking()
            .Where(b => b.Slug == branch && b.IsActive)
            .Select(b => new { b.Id, b.TimeZoneId })
            .SingleOrDefaultAsync(ct);
        if (branchRow is null)
        {
            errors["branch"] = ["Choose a branch."];
            return ApiProblem.Validation(errors);
        }

        var matching = PublicCatalogueEndpoints.Matching(db, category, q);
        var ids = await matching.Select(p => p.Id).ToListAsync(ct);
        var free = await availability.FreeCountsAsync(branchRow.Id, ids, from, to, errors, ct);
        if (free is null)
        {
            return ApiProblem.Validation(errors);
        }

        var (period, periodErrors) = await BookingPeriod.CheckAsync(branchRow.Id, branchRow.TimeZoneId, from, to, Fields, time.GetUtcNow(), calendar, ct);
        if (period is null)
        {
            return ApiProblem.Validation(periodErrors);
        }

        var available = ids.Where(id => free.GetValueOrDefault(id) > 0).ToList();
        var (number, size) = Paging.Normalize(page, pageSize);
        var wanted = available.Skip((number - 1) * size).Take(size).ToList();
        var items = await PublicCatalogueEndpoints.Summaries(PublicCatalogueEndpoints.Matching(db, category, q).Where(p => wanted.Contains(p.Id)))
            .ToListAsync(ct);
        return TypedResults.Ok(new PagedResult<PublicProductSummary>(items, number, size, available.Count));
    }

    internal static PublicPrice ToPrice(PricedQuote priced)
    {
        var line = priced.Quote.Lines[0];
        var currency = priced.Currency;
        return new PublicPrice(
            currency,
            line.Time.IsHalfDay,
            line.Time.Days,
            Money.Of(priced.Quote.Subtotal, currency),
            priced.TaxRate,
            Money.Of(priced.Quote.Tax, currency),
            Money.Of(priced.Quote.Total, currency));
    }
}

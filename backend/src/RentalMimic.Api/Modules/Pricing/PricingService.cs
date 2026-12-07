using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;

namespace RentalMimic.Api.Modules.Pricing;

public sealed record QuoteLineRequest(int ProductId, int Quantity);

/// <summary>What a quote is for. The times are the branch's wall clock, in whole minutes.</summary>
public sealed record QuoteQuery(int BranchId, DateTime PickupAt, DateTime ReturnAt, IReadOnlyList<QuoteLineRequest> Lines, int? CustomerId = null);

public sealed record QuotedBranch(int Id, string Code, string Name, string TimeZoneId, int RegionId, string RegionName);

public sealed record QuotedCustomer(int Id, string Code, string Name, decimal DiscountPercent);

/// <summary>A price list a quote used: a region's, the default, or a customer's own (M9).</summary>
public sealed record AppliedPriceList(int Id, string Name, int? RegionId, DateOnly ValidFrom, int? CustomerId = null);

/// <summary>
/// A product's rates and the list they came from: the customer's own list where it prices the
/// product (M9), otherwise the quote's regional or default list.
/// </summary>
public sealed record QuotedProduct(int ProductId, string Sku, string Name, ProductRateCard Rates, AppliedPriceList PriceList)
{
    /// <summary>Whether the customer's discount applies: never to rates from the customer's own list.</summary>
    public bool Discounted => PriceList.CustomerId is null;
}

/// <summary>
/// A quote and everything it was priced from: the regional or default price list, each product's
/// rates and their list, the customer's discount and the tax rate, so an order can keep them as a
/// snapshot.
/// </summary>
public sealed record PricedQuote(
    QuotedBranch Branch,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    QuotedCustomer? Customer,
    Currency Currency,
    decimal TaxRate,
    AppliedPriceList PriceList,
    IReadOnlyList<QuotedProduct> Products,
    PriceQuote Quote);

/// <summary>A priced quote, field errors, or the reason there is no price.</summary>
public abstract record QuoteResult
{
    private QuoteResult()
    {
    }

    public sealed record Priced(PricedQuote Quote) : QuoteResult;

    /// <summary>Field errors keyed by camelCase path, as a 400 would carry them.</summary>
    public sealed record Invalid(Dictionary<string, string[]> Errors) : QuoteResult;

    /// <summary>No price list applies, or it has no rate for a product: 422 <c>NO_PRICE</c>.</summary>
    public sealed record NoPrice(string Detail) : QuoteResult;
}

/// <summary>The Pricing module's interface for other modules: quotes now, and orders in M5.</summary>
public interface IPricingService
{
    /// <summary>
    /// Resolves the branch, the customer, the products and the price list, then prices the lines
    /// with <see cref="PriceCalculator"/>. Expects a request that has passed its validator.
    /// </summary>
    Task<QuoteResult> QuoteAsync(QuoteQuery query, CancellationToken ct);
}

internal sealed class PricingService(AppDbContext db) : IPricingService
{
    public const string SkippedTimeMessage = "This time does not exist at the branch: the clocks go forward then.";

    public async Task<QuoteResult> QuoteAsync(QuoteQuery query, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var branch = await db.Set<Branch>().AsNoTracking()
            .Where(b => b.Id == query.BranchId)
            .Select(b => new
            {
                Branch = new QuotedBranch(b.Id, b.Code, b.Name, b.TimeZoneId, b.RegionId, b.Region.Name),
                b.IsActive,
                b.Region.Currency,
                b.Region.TaxRate,
            })
            .SingleOrDefaultAsync(ct);
        if (branch is null)
        {
            errors["branchId"] = ["Choose a branch."];
        }
        else if (!branch.IsActive)
        {
            errors["branchId"] = ["This branch is no longer active."];
        }

        var customer = await FindCustomerAsync(query.CustomerId, errors, ct);
        var products = await FindProductsAsync(query.Lines, errors, ct);

        DateTimeOffset? pickupAt = null, returnAt = null;
        if (branch is not null)
        {
            pickupAt = BranchTime.ToInstant(query.PickupAt, branch.Branch.TimeZoneId);
            returnAt = BranchTime.ToInstant(query.ReturnAt, branch.Branch.TimeZoneId);
            if (pickupAt is null)
            {
                errors["pickupAt"] = [SkippedTimeMessage];
            }

            if (returnAt is null)
            {
                errors["returnAt"] = [SkippedTimeMessage];
            }
        }

        if (errors.Count > 0)
        {
            return new QuoteResult.Invalid(errors);
        }

        var pickupDate = DateOnly.FromDateTime(query.PickupAt);
        var regional = await db.PriceLists().AsNoTracking()
            .Where(l => l.RegionId == branch!.Branch.RegionId && l.Currency == branch.Currency && l.ValidFrom <= pickupDate)
            .OrderByDescending(l => l.ValidFrom)
            .FirstOrDefaultAsync(ct);
        var list = regional ?? await db.PriceLists().AsNoTracking()
            .Where(l => l.RegionId == null && l.CustomerId == null && l.ValidFrom <= pickupDate)
            .OrderByDescending(l => l.ValidFrom)
            .FirstOrDefaultAsync(ct);
        var date = pickupDate.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        if (list is null)
        {
            return new QuoteResult.NoPrice($"No price list applies to {branch!.Branch.RegionName} on {date}.");
        }

        if (list.Currency != branch!.Currency)
        {
            return new QuoteResult.NoPrice(
                $"{branch.Branch.RegionName} has no price list on {date}, and the default list, {list.Name}, is in {list.Currency}, not {branch.Currency}.");
        }

        var productIds = products.Keys.ToList();
        var applied = new AppliedPriceList(list.Id, list.Name, list.RegionId, list.ValidFrom);
        var rates = await RatesAsync(list.Id, productIds, ct);

        // The customer's own list in the branch's currency adds to the base list: only its newest
        // version counts, and a product it leaves out keeps the base list's rates.
        var own = customer is null ? null : await db.PriceLists().AsNoTracking()
            .Where(l => l.CustomerId == customer.Id && l.Currency == branch.Currency && l.ValidFrom <= pickupDate)
            .OrderByDescending(l => l.ValidFrom)
            .Select(l => new AppliedPriceList(l.Id, l.Name, null, l.ValidFrom, l.CustomerId))
            .FirstOrDefaultAsync(ct);
        var ownRates = own is null ? [] : await RatesAsync(own.Id, productIds, ct);
        var unpriced = query.Lines
            .Where(l => !rates.ContainsKey(l.ProductId) && !ownRates.ContainsKey(l.ProductId))
            .Select(l => products[l.ProductId].Sku)
            .ToList();
        if (unpriced.Count > 0)
        {
            return new QuoteResult.NoPrice($"{list.Name} has no rates for {string.Join(", ", unpriced)}.");
        }

        var quoted = query.Lines
            .Select(l => products[l.ProductId])
            .Select(p => ownRates.TryGetValue(p.Id, out var rate)
                ? new QuotedProduct(p.Id, p.Sku, p.Name, ToCard(rate), own!)
                : new QuotedProduct(p.Id, p.Sku, p.Name, ToCard(rates[p.Id]), applied))
            .ToList();
        var quote = PriceCalculator.Calculate(new PricingInput(
            query.PickupAt,
            query.ReturnAt,
            [.. query.Lines.Select((l, i) => new PricingLine(l.ProductId, l.Quantity, quoted[i].Rates, Discounted: quoted[i].Discounted))],
            customer?.DiscountPercent ?? 0,
            branch.TaxRate));

        var zone = branch.Branch.TimeZoneId;
        return new QuoteResult.Priced(new PricedQuote(
            branch.Branch,
            BranchTime.AtBranch(pickupAt!.Value, zone),
            BranchTime.AtBranch(returnAt!.Value, zone),
            customer,
            branch.Currency,
            branch.TaxRate,
            applied,
            quoted,
            quote));
    }

    private async Task<QuotedCustomer?> FindCustomerAsync(int? customerId, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (customerId is not { } id)
        {
            return null;
        }

        var customer = await db.Set<Customer>().AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new { Customer = new QuotedCustomer(c.Id, c.Code, c.Name, c.DiscountPercent), c.IsActive })
            .SingleOrDefaultAsync(ct);
        if (customer is null)
        {
            errors["customerId"] = ["Choose a customer."];
            return null;
        }

        if (!customer.IsActive)
        {
            errors["customerId"] = ["This customer is inactive."];
        }

        return customer.Customer;
    }

    private async Task<Dictionary<int, (int Id, string Sku, string Name)>> FindProductsAsync(
        IReadOnlyList<QuoteLineRequest> lines, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var ids = lines.Select(l => l.ProductId).Distinct().ToList();
        var found = await db.Products().AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Sku, p.Name, p.IsActive })
            .ToListAsync(ct);
        var byId = found.ToDictionary(p => p.Id);
        for (var i = 0; i < lines.Count; i++)
        {
            if (!byId.TryGetValue(lines[i].ProductId, out var product))
            {
                errors[$"lines[{i}].productId"] = ["Choose a product."];
            }
            else if (!product.IsActive)
            {
                errors[$"lines[{i}].productId"] = ["This product is no longer offered."];
            }
        }

        return found.ToDictionary(p => p.Id, p => (p.Id, p.Sku, p.Name));
    }

    private Task<Dictionary<int, PriceRate>> RatesAsync(int listId, List<int> productIds, CancellationToken ct) =>
        db.PriceRates().AsNoTracking()
            .Where(r => r.PriceListId == listId && productIds.Contains(r.ProductId))
            .ToDictionaryAsync(r => r.ProductId, ct);

    private static ProductRateCard ToCard(PriceRate rate) =>
        new(rate.HalfDayRate, rate.DayRate, rate.WeekRate, rate.MonthRate, rate.MinimumCharge, rate.WeekendRate, rate.LongTermRate);
}

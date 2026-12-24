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

    /// <summary>
    /// The list price of each product, for the quantity asked, for a period at a branch, priced as a quote of
    /// that single product would be (no customer), but with the branch, the list and the rates read
    /// once. A product with no rate has no entry. Field errors are keyed as a quote's are.
    /// </summary>
    Task<ListPriceResult> ListPricesAsync(ListPriceQuery query, CancellationToken ct);

    /// <summary>
    /// For each product that has one, the lowest day rate of the list prices that apply on
    /// <paramref name="today"/> at the active branches, for each currency: the list a quote would
    /// use (the region's latest version, else the default list), never a customer's own. Rates
    /// exclude tax. Currencies are never compared with each other.
    /// <para>
    /// With a <paramref name="customerId"/> (M22) the answer is that customer's: only the currencies
    /// their own list is in, and at each branch their own rate, or the base rate less their discount
    /// for a product their list leaves out, as a quote would charge.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<ProductDayRate>> LowestDayRatesAsync(
        IReadOnlyCollection<int> productIds, DateOnly today, CancellationToken ct, int? customerId = null);
}

/// <summary>The times are the branch's wall clock, in whole minutes. Each product is priced for <paramref name="Quantity"/> units.</summary>
public sealed record ListPriceQuery(int BranchId, DateTime PickupAt, DateTime ReturnAt, IReadOnlyCollection<int> ProductIds, int Quantity = 1);

/// <summary>Each priced product's quote of one unit, or the field errors that stopped the pricing.</summary>
public sealed record ListPriceResult(IReadOnlyDictionary<int, PricedQuote> Quotes, Dictionary<string, string[]>? Errors);

/// <summary>The lowest day rate for a product in one currency, and the first active branch (by name) that has it.</summary>
public sealed record ProductDayRate(int ProductId, Currency Currency, decimal DayRate, int BranchId);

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
        var list = await FindListAsync(branch!.Branch.RegionId, branch.Currency, pickupDate, ct);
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

    public async Task<ListPriceResult> ListPricesAsync(ListPriceQuery query, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var branch = await db.Set<Branch>().AsNoTracking()
            .Where(b => b.Id == query.BranchId && b.IsActive)
            .Select(b => new
            {
                Branch = new QuotedBranch(b.Id, b.Code, b.Name, b.TimeZoneId, b.RegionId, b.Region.Name),
                b.Region.Currency,
                b.Region.TaxRate,
            })
            .SingleOrDefaultAsync(ct);
        if (branch is null)
        {
            errors["branchId"] = ["Choose a branch."];
            return new ListPriceResult(new Dictionary<int, PricedQuote>(), errors);
        }

        var pickupAt = BranchTime.ToInstant(query.PickupAt, branch.Branch.TimeZoneId);
        var returnAt = BranchTime.ToInstant(query.ReturnAt, branch.Branch.TimeZoneId);
        if (pickupAt is null)
        {
            errors["pickupAt"] = [SkippedTimeMessage];
        }

        if (returnAt is null)
        {
            errors["returnAt"] = [SkippedTimeMessage];
        }

        if (errors.Count > 0)
        {
            return new ListPriceResult(new Dictionary<int, PricedQuote>(), errors);
        }

        var ids = query.ProductIds.ToList();
        var list = await FindListAsync(branch.Branch.RegionId, branch.Currency, DateOnly.FromDateTime(query.PickupAt), ct);
        var quotes = new Dictionary<int, PricedQuote>();
        if (list is null || list.Currency != branch.Currency || ids.Count == 0)
        {
            return new ListPriceResult(quotes, null);
        }

        var products = await db.Products().AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.IsActive)
            .Select(p => new { p.Id, p.Sku, p.Name })
            .ToDictionaryAsync(p => p.Id, ct);
        var rates = await RatesAsync(list.Id, ids, ct);
        var applied = new AppliedPriceList(list.Id, list.Name, list.RegionId, list.ValidFrom);
        var zone = branch.Branch.TimeZoneId;
        foreach (var id in ids)
        {
            if (!products.TryGetValue(id, out var product) || !rates.TryGetValue(id, out var rate))
            {
                continue;
            }

            var card = ToCard(rate);
            var quote = PriceCalculator.Calculate(new PricingInput(
                query.PickupAt, query.ReturnAt, [new PricingLine(id, query.Quantity, card, Discounted: true)], 0, branch.TaxRate));
            quotes[id] = new PricedQuote(
                branch.Branch,
                BranchTime.AtBranch(pickupAt!.Value, zone),
                BranchTime.AtBranch(returnAt!.Value, zone),
                null,
                branch.Currency,
                branch.TaxRate,
                applied,
                [new QuotedProduct(id, product.Sku, product.Name, card, applied)],
                quote);
        }

        return new ListPriceResult(quotes, null);
    }

    /// <summary>The region's latest version of its list in the region's currency from <paramref name="date"/> back, else the default list.</summary>
    private async Task<PriceList?> FindListAsync(int regionId, Currency currency, DateOnly date, CancellationToken ct)
    {
        var regional = await db.PriceLists().AsNoTracking()
            .Where(l => l.RegionId == regionId && l.Currency == currency && l.ValidFrom <= date)
            .OrderByDescending(l => l.ValidFrom)
            .FirstOrDefaultAsync(ct);
        return regional ?? await db.PriceLists().AsNoTracking()
            .Where(l => l.RegionId == null && l.CustomerId == null && l.ValidFrom <= date)
            .OrderByDescending(l => l.ValidFrom)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<ProductDayRate>> LowestDayRatesAsync(
        IReadOnlyCollection<int> productIds, DateOnly today, CancellationToken ct, int? customerId = null)
    {
        if (productIds.Count == 0)
        {
            return [];
        }

        var branches = await db.Set<Branch>().AsNoTracking()
            .Where(b => b.IsActive)
            .OrderBy(b => b.Name).ThenBy(b => b.Id)
            .Select(b => new { b.Id, b.RegionId, b.Region.Currency })
            .ToListAsync(ct);
        var regionIds = branches.Select(b => b.RegionId).Distinct().ToList();
        var regional = await db.PriceLists().AsNoTracking()
            .Where(l => l.RegionId != null && regionIds.Contains(l.RegionId.Value) && l.ValidFrom <= today)
            .Select(l => new { l.Id, RegionId = l.RegionId!.Value, l.Currency, l.ValidFrom })
            .ToListAsync(ct);
        var fallback = await db.PriceLists().AsNoTracking()
            .Where(l => l.RegionId == null && l.CustomerId == null && l.ValidFrom <= today)
            .OrderByDescending(l => l.ValidFrom)
            .Select(l => new { l.Id, l.Currency })
            .FirstOrDefaultAsync(ct);

        // Each branch's list, as a quote picks it: the region's latest version in the region's currency, else the default.
        var listOf = new Dictionary<int, (int ListId, Currency Currency)>();
        foreach (var branch in branches)
        {
            var own = regional
                .Where(l => l.RegionId == branch.RegionId && l.Currency == branch.Currency)
                .OrderByDescending(l => l.ValidFrom)
                .FirstOrDefault();
            if (own is not null)
            {
                listOf[branch.Id] = (own.Id, branch.Currency);
            }
            else if (fallback is not null)
            {
                listOf[branch.Id] = (fallback.Id, branch.Currency);
            }
        }

        var ids = productIds.ToList();
        var listIds = listOf.Values.Select(v => v.ListId).Distinct().ToList();
        var rates = await db.PriceRates().AsNoTracking()
            .Where(r => listIds.Contains(r.PriceListId) && ids.Contains(r.ProductId))
            .Select(r => new { r.PriceListId, r.ProductId, r.DayRate })
            .ToListAsync(ct);

        // The newest version of the customer's own list in each currency, and its rates.
        var ownLists = new Dictionary<Currency, Dictionary<int, decimal>>();
        var discount = 0m;
        if (customerId is { } customer)
        {
            var lists = await db.PriceLists().AsNoTracking()
                .Where(l => l.CustomerId == customer && l.ValidFrom <= today)
                .Select(l => new { l.Id, l.Currency, l.ValidFrom })
                .ToListAsync(ct);
            foreach (var latest in lists.GroupBy(l => l.Currency).Select(g => g.MaxBy(l => l.ValidFrom)!))
            {
                ownLists[latest.Currency] = (await RatesAsync(latest.Id, ids, ct)).ToDictionary(r => r.Key, r => r.Value.DayRate);
            }

            discount = await db.Customers().Where(c => c.Id == customer).Select(c => c.DiscountPercent).SingleAsync(ct);
        }

        var best = new Dictionary<(int ProductId, Currency Currency), ProductDayRate>();
        foreach (var branch in branches)
        {
            if (!listOf.TryGetValue(branch.Id, out var list))
            {
                continue;
            }

            var offered = rates.Where(r => r.PriceListId == list.ListId).ToDictionary(r => r.ProductId, r => r.DayRate);
            if (customerId is not null)
            {
                if (!ownLists.TryGetValue(list.Currency, out var ownRates))
                {
                    continue;
                }

                offered = offered.ToDictionary(r => r.Key, r => Math.Round(r.Value * (100 - discount) / 100, 2, MidpointRounding.AwayFromZero));
                foreach (var (productId, dayRate) in ownRates)
                {
                    offered[productId] = dayRate;
                }
            }

            foreach (var (productId, dayRate) in offered)
            {
                var key = (productId, list.Currency);
                if (!best.TryGetValue(key, out var current) || dayRate < current.DayRate)
                {
                    best[key] = new ProductDayRate(productId, list.Currency, dayRate, branch.Id);
                }
            }
        }

        return best.Values.OrderBy(r => r.ProductId).ThenBy(r => r.Currency).ToList();
    }

    private Task<Dictionary<int, PriceRate>> RatesAsync(int listId, List<int> productIds, CancellationToken ct) =>
        db.PriceRates().AsNoTracking()
            .Where(r => r.PriceListId == listId && productIds.Contains(r.ProductId))
            .ToDictionaryAsync(r => r.ProductId, ct);

    private static ProductRateCard ToCard(PriceRate rate) =>
        new(rate.HalfDayRate, rate.DayRate, rate.WeekRate, rate.MonthRate, rate.MinimumCharge, rate.WeekendRate, rate.LongTermRate);
}

using System.Text.Json;
using System.Text.Json.Serialization;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>Part of a line's stored breakdown, such as <c>2 × Day at 180.00</c>.</summary>
public sealed record BreakdownUnit(ChargeUnit Unit, int Count, decimal Rate);

/// <summary>
/// A part of a line priced on its own (M8): its units, when they came back (null while they are
/// out, priced to the planned return), its time and working, one unit's charge and its gross.
/// </summary>
public sealed record LinePartBreakdown(
    IReadOnlyList<int> AssetIds,
    DateTimeOffset? ReturnedAt,
    bool IsHalfDay,
    int ChargeableDays,
    IReadOnlyList<BreakdownUnit> Units,
    decimal RentalCharge,
    bool MinimumChargeApplied,
    decimal Gross);

/// <summary>
/// A line's stored working: the units it is charged for, one unit's charge, and whether the
/// minimum charge applied. <c>Parts</c> is there only for a line priced in more than one part;
/// without it, as in every breakdown stored before M8, the line is one part.
/// </summary>
public sealed record LineBreakdown(
    IReadOnlyList<BreakdownUnit> Units, decimal RentalCharge, bool MinimumChargeApplied, IReadOnlyList<LinePartBreakdown>? Parts = null);

/// <summary>A unit swapped at check-out: the tag that was allocated and the tag that went out.</summary>
public sealed record UnitSwap(string From, string To);

/// <summary>
/// What an event changed, as stored in <c>OrderEvents.Data</c>. Every field is optional: an event
/// carries the ones that apply to it.
/// </summary>
public sealed record OrderEventData(
    Money? Total = null,
    IReadOnlyList<string>? Units = null,
    IReadOnlyList<UnitSwap>? Swaps = null,
    IReadOnlyList<string>? Damaged = null,
    string? Reason = null,
    Money? Deposit = null,
    Money? Amount = null,
    string? Detail = null);

/// <summary>The JSON stored in order lines and events: camelCase, enums by name, amounts as numbers.</summary>
internal static class OrderJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidOperationException($"Stored JSON is not a {typeof(T).Name}.");
}

/// <summary>Puts a price on an order: from a quote of the current price list, or from its own snapshot.</summary>
internal static class OrderPricing
{
    /// <summary>
    /// Sets the period, and what the order is priced with: the price list, the customer's
    /// discount, the tax rate and each line's rates. Lines keep their IDs when their product stays;
    /// lines for other products are added or removed. Then sets the amounts.
    /// </summary>
    public static void Reprice(Order order, PricedQuote priced, DateTime localPickup, DateTime localReturn)
    {
        order.PickupAt = priced.PickupAt.ToUniversalTime();
        order.ReturnAt = priced.ReturnAt.ToUniversalTime();
        order.PickupDate = DateOnly.FromDateTime(localPickup);
        order.ReturnDate = DateOnly.FromDateTime(localReturn);
        order.CustomerId = priced.Customer?.Id ?? throw new InvalidOperationException("An order has a customer.");
        order.PriceListId = priced.PriceList.Id;
        order.Currency = priced.Currency;
        order.DiscountPercent = priced.Customer.DiscountPercent;
        order.TaxRate = priced.TaxRate;

        var products = priced.Products.Select(p => p.ProductId).ToHashSet();
        order.Lines.RemoveAll(l => !products.Contains(l.ProductId));
        foreach (var (product, quoted) in priced.Products.Zip(priced.Quote.Lines))
        {
            var line = order.Lines.SingleOrDefault(l => l.ProductId == product.ProductId);
            if (line is null)
            {
                line = new OrderLine { ProductId = product.ProductId };
                order.Lines.Add(line);
            }

            line.Quantity = quoted.Quantity;
            line.PriceListId = product.PriceList.Id;
            line.RatesSnapshot = OrderJson.Write(product.Rates);
        }

        SetAmounts(order, priced.Quote);
    }

    /// <summary>
    /// Prices an order on rent from its actual pickup with its snapshot, each unit to its own
    /// return (M8): the units that came back at the same moment are a part, and the units still
    /// out are another, priced to the planned return, or to <paramref name="now"/> once that has
    /// passed. A line priced from the customer's own list, not the order's, has no discount (M9).
    /// Sets the amounts, with each line's parts.
    /// </summary>
    public static void PriceByReturn(Order order, string timeZoneId, DateTimeOffset now)
    {
        var pickedUpAt = order.ActualPickupAt ?? throw new InvalidOperationException("Only an order that was picked up is priced by return.");
        var stillOutUntil = order.ReturnAt > now ? order.ReturnAt : now;
        DateTime Local(DateTimeOffset instant) => BranchTime.AtBranch(instant, timeZoneId).DateTime;

        var groups = order.Lines.ToDictionary(
            l => l.ProductId,
            l => l.Assets
                .GroupBy(a => a.ReturnedAt)
                .Select(g => (ReturnedAt: g.Key, Until: g.Key ?? stillOutUntil, AssetIds: (IReadOnlyList<int>)[.. g.Select(a => a.AssetId).Order()]))
                .OrderBy(g => g.Until)
                .ThenBy(g => g.ReturnedAt is null)
                .ToList());
        var quote = PriceCalculator.Calculate(new PricingInput(
            Local(pickedUpAt),
            Local(stillOutUntil),
            [.. order.Lines.Select(l => new PricingLine(
                l.ProductId,
                l.Quantity,
                OrderJson.Read<ProductRateCard>(l.RatesSnapshot),
                [.. groups[l.ProductId].Select(g => new PricingPart(g.AssetIds.Count, Local(g.Until)))],
                Discounted: l.PriceListId == order.PriceListId))],
            order.DiscountPercent,
            order.TaxRate));
        SetAmounts(order, quote, groups.ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<(DateTimeOffset? ReturnedAt, IReadOnlyList<int> AssetIds)>)[.. g.Value.Select(p => (p.ReturnedAt, p.AssetIds))]));
    }

    /// <summary>
    /// Sets each line's working and amounts, matched by product, and the order's totals. With
    /// <paramref name="parts"/>, a line priced in more than one part keeps each part's units, in
    /// the order the calculator lists its parts.
    /// </summary>
    public static void SetAmounts(
        Order order,
        PriceQuote quote,
        IReadOnlyDictionary<int, IReadOnlyList<(DateTimeOffset? ReturnedAt, IReadOnlyList<int> AssetIds)>>? parts = null)
    {
        static IReadOnlyList<BreakdownUnit> Units(IEnumerable<ChargeUnitCount> units) =>
            [.. units.Select(u => new BreakdownUnit(u.Unit, u.Count, u.Rate))];

        foreach (var priced in quote.Lines)
        {
            var line = order.Lines.Single(l => l.ProductId == priced.ProductId);
            IReadOnlyList<LinePartBreakdown>? stored = null;
            if (priced.Parts.Count > 1 && parts is not null)
            {
                stored = [.. priced.Parts.Zip(parts[priced.ProductId], (part, units) => new LinePartBreakdown(
                    units.AssetIds,
                    units.ReturnedAt,
                    part.Time.IsHalfDay,
                    part.Time.Days,
                    Units(part.Units),
                    part.RentalCharge,
                    part.MinimumChargeApplied,
                    part.Gross))];
            }

            line.IsHalfDay = priced.Time.IsHalfDay;
            line.ChargeableDays = priced.Time.Days;
            line.Breakdown = OrderJson.Write(new LineBreakdown(Units(priced.Units), priced.RentalCharge, priced.MinimumChargeApplied, stored));
            line.Gross = priced.Gross;
            line.Discount = priced.Discount;
            line.Net = priced.Net;
        }

        order.Gross = quote.Gross;
        order.Discount = quote.Discount;
        order.Subtotal = quote.Subtotal;
        order.Tax = quote.Tax;
        order.Total = quote.Total;
    }

    public static Money TotalOf(Order order) => Money.Of(order.Total, order.Currency);

    /// <summary>The query a request needs to price an order's lines for a branch-local period.</summary>
    public static QuoteQuery QueryFor(int branchId, int customerId, DateTime localPickup, DateTime localReturn, IEnumerable<OrderLineRequest> lines) =>
        new(branchId, localPickup, localReturn, [.. lines.Select(l => new QuoteLineRequest(l.ProductId, l.Quantity))], customerId);

    /// <summary>The planned times as the branch's wall clock, for pricing and editing.</summary>
    public static (DateTime Pickup, DateTime Return) LocalPeriod(Order order, string timeZoneId) =>
        (BranchTime.AtBranch(order.PickupAt, timeZoneId).DateTime, BranchTime.AtBranch(order.ReturnAt, timeZoneId).DateTime);
}

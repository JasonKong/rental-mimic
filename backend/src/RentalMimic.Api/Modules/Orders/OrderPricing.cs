using System.Text.Json;
using System.Text.Json.Serialization;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>Part of a line's stored breakdown, such as <c>2 × Day at 180.00</c>.</summary>
public sealed record BreakdownUnit(ChargeUnit Unit, int Count, decimal Rate);

/// <summary>A line's stored working: the units it is charged for, one unit's charge, and whether the minimum charge applied.</summary>
public sealed record LineBreakdown(IReadOnlyList<BreakdownUnit> Units, decimal RentalCharge, bool MinimumChargeApplied);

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
    string? Reason = null);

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
            line.RatesSnapshot = OrderJson.Write(product.Rates);
        }

        SetAmounts(order, priced.Quote);
    }

    /// <summary>
    /// Prices a period with the rates, discount and tax rate the order was last priced with, as
    /// check-in does for the actual period.
    /// </summary>
    public static PriceQuote PriceWithSnapshot(Order order, DateTime localPickup, DateTime localReturn) =>
        PriceCalculator.Calculate(new PricingInput(
            localPickup,
            localReturn,
            [.. order.Lines.Select(l => new PricingLine(l.ProductId, l.Quantity, OrderJson.Read<ProductRateCard>(l.RatesSnapshot)))],
            order.DiscountPercent,
            order.TaxRate));

    /// <summary>Sets each line's working and amounts, matched by product, and the order's totals.</summary>
    public static void SetAmounts(Order order, PriceQuote quote)
    {
        foreach (var priced in quote.Lines)
        {
            var line = order.Lines.Single(l => l.ProductId == priced.ProductId);
            line.IsHalfDay = priced.Time.IsHalfDay;
            line.ChargeableDays = priced.Time.Days;
            line.Breakdown = OrderJson.Write(new LineBreakdown(
                [.. priced.Units.Select(u => new BreakdownUnit(u.Unit, u.Count, u.Rate))], priced.RentalCharge, priced.MinimumChargeApplied));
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

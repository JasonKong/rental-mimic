using FluentValidation;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

public sealed record OrderLineRequest(int ProductId, int Quantity);

/// <summary>What a quote and an edit share. The times are the branch's local time in whole minutes, without an offset.</summary>
public interface IOrderDetails
{
    int CustomerId { get; }

    DateTime PickupAt { get; }

    DateTime ReturnAt { get; }

    IReadOnlyList<OrderLineRequest> Lines { get; }

    string? Notes { get; }
}

/// <summary>A new order, saved as a quote.</summary>
public sealed record CreateOrderRequest(
    int BranchId,
    int CustomerId,
    DateTime PickupAt,
    DateTime ReturnAt,
    IReadOnlyList<OrderLineRequest> Lines,
    string? Notes = null) : IOrderDetails;

/// <summary>New details for a quote or a reserved order. The branch stays as it is.</summary>
public sealed record UpdateOrderRequest(
    int CustomerId,
    DateTime PickupAt,
    DateTime ReturnAt,
    IReadOnlyList<OrderLineRequest> Lines,
    string? Notes = null) : IOrderDetails;

public static class OrderRules
{
    public const int MaxLines = QuoteRules.MaxLines;

    public const int MaxQuantity = QuoteRules.MaxQuantity;

    public const int MaxDays = QuoteRules.MaxDays;

    public const int MaxNotesLength = OrderConfiguration.MaxNotesLength;

    /// <summary>The request fields an order's period errors are keyed by.</summary>
    internal static readonly PeriodFields Period = new("pickupAt", "returnAt", "pickup");
}

internal sealed class OrderDetailsValidator : AbstractValidator<IOrderDetails>
{
    public OrderDetailsValidator()
    {
        RuleFor(o => o.CustomerId).GreaterThan(0).WithMessage("Choose a customer.");
        RuleFor(o => o.PickupAt).Must(BranchTime.IsLocalMinute).WithMessage(QuoteRules.LocalTimeMessage);
        RuleFor(o => o.ReturnAt).Cascade(CascadeMode.Stop)
            .Must(BranchTime.IsLocalMinute).WithMessage(QuoteRules.LocalTimeMessage)
            .GreaterThan(o => o.PickupAt).WithMessage("Return after the pickup.")
            .Must((o, end) => end - o.PickupAt <= TimeSpan.FromDays(OrderRules.MaxDays))
            .WithMessage($"Cover at most {OrderRules.MaxDays} days.");
        RuleFor(o => o.Lines).Must(lines => lines.Count is >= 1 and <= OrderRules.MaxLines)
            .WithMessage($"Add 1 to {OrderRules.MaxLines} products.");
        RuleForEach(o => o.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).GreaterThan(0).WithMessage("Choose a product.");
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, OrderRules.MaxQuantity)
                .WithMessage($"Order 1 to {OrderRules.MaxQuantity} units.");
        });
        RuleFor(o => o.Lines).Custom((lines, context) =>
        {
            var seen = new HashSet<int>();
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].ProductId > 0 && !seen.Add(lines[i].ProductId))
                {
                    context.AddFailure($"Lines[{i}].ProductId", "This product is already listed.");
                }
            }
        });
        RuleFor(o => o.Notes).MaximumLength(OrderRules.MaxNotesLength)
            .WithMessage($"Use at most {OrderRules.MaxNotesLength} characters.");
    }
}

public sealed class CreateOrderRequestValidator : AbstractValidator<CreateOrderRequest>
{
    public CreateOrderRequestValidator()
    {
        RuleFor(o => o.BranchId).GreaterThan(0).WithMessage("Choose a branch.");
        Include(new OrderDetailsValidator());
    }
}

public sealed class UpdateOrderRequestValidator : AbstractValidator<UpdateOrderRequest>
{
    public UpdateOrderRequestValidator() => Include(new OrderDetailsValidator());
}

public sealed record OrderBranch(int Id, string Code, string Name, string TimeZoneId);

public sealed record OrderCustomer(int Id, string Code, string Name, CustomerType Type);

/// <summary>A price list: the order's regional or default list, or a line's customer list (M9).</summary>
public sealed record OrderPriceList(int Id, string Name, DateOnly ValidFrom, int? CustomerId);

/// <summary>The rates a line was priced at, excluding tax. Lines priced before M9 have no weekend or long-term rate.</summary>
public sealed record OrderRates(
    Money? HalfDayRate, Money DayRate, Money WeekRate, Money MonthRate, Money MinimumCharge, Money? WeekendRate, Money? LongTermRate);

/// <summary>A unit allocated to a line. The times are instants at the branch's offset.</summary>
public sealed record OrderUnit(
    int AssetId,
    string AssetTag,
    AssetStatus AssetStatus,
    DateTimeOffset? PickedUpAt,
    DateTimeOffset? ReturnedAt,
    ReturnCondition? ReturnCondition,
    string? ReturnNote);

/// <summary>
/// Units of a line priced together (M8): those that came back at the same moment, or those still
/// out, priced to the planned return (<c>returnedAt</c> null). <c>rentalCharge</c> is for one
/// unit; <c>gross</c> is for the part's units, each raised to the minimum charge when that is
/// more; <c>rate</c> says which rate gave the rental charge (M9). A line priced for one period has
/// one part, with all its units.
/// </summary>
public sealed record OrderLinePart(
    int Quantity,
    IReadOnlyList<string> AssetTags,
    DateTimeOffset? ReturnedAt,
    bool IsHalfDay,
    int ChargeableDays,
    AppliedRate Rate,
    IReadOnlyList<QuoteUnit> Units,
    Money RentalCharge,
    bool MinimumChargeApplied,
    Money Gross);

/// <summary>
/// A line with its working, as the quote API shows it, its parts and its units. <c>rentalCharge</c>
/// is for one unit; <c>gross</c> is for the quantity, raised to the minimum charge when that is
/// more. A line priced in parts shows its last part's time and working, and the sum of its parts.
/// <c>priceList</c> is the list its rates came from (M9): a line from the customer's own list has
/// no discount.
/// </summary>
public sealed record OrderLineResponse(
    int Id,
    int ProductId,
    string Sku,
    string ProductName,
    int Quantity,
    OrderPriceList PriceList,
    OrderRates Rates,
    bool IsHalfDay,
    int ChargeableDays,
    AppliedRate Rate,
    IReadOnlyList<QuoteUnit> Units,
    Money RentalCharge,
    bool MinimumChargeApplied,
    Money Gross,
    Money Discount,
    Money Net,
    IReadOnlyList<OrderLinePart> Parts,
    IReadOnlyList<OrderUnit> Assets);

/// <summary>
/// An order. The times are instants at the branch's offset; <c>quoteValidUntil</c> is a
/// branch-local date. <c>allowedActions</c> are the actions its status and dates allow now.
/// <c>source</c> is where it was placed: by staff or on the storefront (M13).
/// </summary>
public sealed record OrderResponse(
    int Id,
    string Number,
    OrderStatus Status,
    OrderSource Source,
    OrderBranch Branch,
    OrderCustomer Customer,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    DateTimeOffset? ActualPickupAt,
    DateTimeOffset? ActualReturnAt,
    DateOnly QuoteValidUntil,
    OrderPriceList PriceList,
    Currency Currency,
    decimal DiscountPercent,
    decimal TaxRate,
    IReadOnlyList<OrderLineResponse> Lines,
    Money Gross,
    Money Discount,
    Money Subtotal,
    Money Tax,
    Money Total,
    string? Notes,
    IReadOnlyList<OrderAction> AllowedActions,
    DateTimeOffset CreatedAt,
    string Version);

/// <summary>An order in a list, with where it was placed (M13). The times are instants at the branch's offset.</summary>
public sealed record OrderSummary(
    int Id,
    string Number,
    OrderStatus Status,
    OrderSource Source,
    int BranchId,
    string BranchCode,
    int CustomerId,
    string CustomerCode,
    string CustomerName,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    DateOnly QuoteValidUntil,
    Money Total);

/// <summary>
/// Something that happened to an order, and who did it. <c>at</c> is an instant at the branch's
/// offset. <c>byCustomer</c> is true when a customer's storefront login acted (M13), which the back
/// office shows as "Online customer".
/// </summary>
public sealed record OrderEventResponse(
    int Id,
    OrderEventType Type,
    OrderStatus? FromStatus,
    OrderStatus ToStatus,
    DateTimeOffset At,
    int By,
    string ByName,
    bool ByCustomer,
    OrderEventData? Data);

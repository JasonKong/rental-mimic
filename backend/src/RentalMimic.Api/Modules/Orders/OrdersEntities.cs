using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Orders;

public enum ReturnCondition
{
    Good,
    Damaged,
}

/// <summary>Where an order was placed (M13): by staff in the back office, or by a customer on the storefront.</summary>
public enum OrderSource
{
    BackOffice,
    Online,
}

public enum OrderEventType
{
    Created,
    Edited,
    Confirmed,
    CheckedOut,
    CheckedIn,
    Closed,
    Cancelled,

    /// <summary>An online order's deposit was paid (M14); the order's status does not change.</summary>
    DepositPaid,

    /// <summary>An online order's paid deposit was refunded (M14).</summary>
    DepositRefunded,

    /// <summary>A charge was added to a returned order (M16); the order's status does not change.</summary>
    ChargeAdded,

    /// <summary>A charge was removed from a returned order (M16).</summary>
    ChargeRemoved,

    /// <summary>A payment was taken at the branch (M16).</summary>
    PaymentTaken,

    /// <summary>Money was given back at the branch (M16).</summary>
    RefundGiven,

    /// <summary>An order was closed with a balance still owed (M16).</summary>
    WrittenOff,

    /// <summary>A credit note was issued for a closed order (M21); the status does not change.</summary>
    CreditNoteIssued,
    DebitNoteIssued,
    CreditNoteReversed,
}

/// <summary>
/// A rental, from quote to close. The times are instants; the price list, the customer's discount
/// and the tax rate are kept as they were when the order was last priced, so check-in can price
/// the actual period with the same rates.
/// </summary>
public sealed class Order : AuditableEntity
{
    public int Id { get; set; }

    /// <summary><c>&lt;BranchCode&gt;-&lt;000000&gt;</c>, from the <c>OrderNumbers</c> sequence.</summary>
    public string Number { get; set; } = string.Empty;

    public int BranchId { get; set; }

    public int CustomerId { get; set; }

    public OrderStatus Status { get; set; }

    /// <summary>Where the order was placed (M13); orders from before M13 are <see cref="OrderSource.BackOffice"/>.</summary>
    public OrderSource Source { get; set; }

    public DateTimeOffset PickupAt { get; set; }

    public DateTimeOffset ReturnAt { get; set; }

    /// <summary>The pickup's date at the branch, for lists and the branch board.</summary>
    public DateOnly PickupDate { get; set; }

    /// <summary>The return's date at the branch, for lists and the branch board.</summary>
    public DateOnly ReturnDate { get; set; }

    public DateTimeOffset? ActualPickupAt { get; set; }

    public DateTimeOffset? ActualReturnAt { get; set; }

    /// <summary>The last branch-local day the quote can be confirmed.</summary>
    public DateOnly QuoteValidUntil { get; set; }

    /// <summary>The price list the order was last priced from.</summary>
    public int PriceListId { get; set; }

    public Currency Currency { get; set; }

    /// <summary>The customer's discount when the order was last priced, such as 12.5.</summary>
    public decimal DiscountPercent { get; set; }

    /// <summary>The region's tax rate when the order was last priced, such as 0.15.</summary>
    public decimal TaxRate { get; set; }

    public decimal Gross { get; set; }

    public decimal Discount { get; set; }

    public decimal Subtotal { get; set; }

    public decimal Tax { get; set; }

    public decimal Total { get; set; }

    public string? Notes { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public List<OrderLine> Lines { get; set; } = [];

    /// <summary>Only for adding events with the order; it is not loaded with it.</summary>
    public List<OrderEvent> Events { get; set; } = [];
}

/// <summary>
/// A product on an order. <see cref="RatesSnapshot"/> and <see cref="Breakdown"/> are JSON:
/// the rates it was priced at, and the working of its price. <see cref="PriceListId"/> is the
/// list the rates came from (M9): the order's own, or the customer's.
/// </summary>
public sealed class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public int ProductId { get; set; }

    public int Quantity { get; set; }

    public int PriceListId { get; set; }

    public string RatesSnapshot { get; set; } = string.Empty;

    public bool IsHalfDay { get; set; }

    public int ChargeableDays { get; set; }

    public string Breakdown { get; set; } = string.Empty;

    public decimal Gross { get; set; }

    public decimal Discount { get; set; }

    public decimal Net { get; set; }

    public List<OrderLineAsset> Assets { get; set; } = [];
}

/// <summary>A unit allocated to a line, with the booking that holds it.</summary>
public sealed class OrderLineAsset
{
    public int Id { get; set; }

    public int OrderLineId { get; set; }

    public int AssetId { get; set; }

    public int BookingId { get; set; }

    public DateTimeOffset? PickedUpAt { get; set; }

    public DateTimeOffset? ReturnedAt { get; set; }

    public ReturnCondition? ReturnCondition { get; set; }

    public string? ReturnNote { get; set; }
}

/// <summary>Something that happened to an order. Insert only: events are never changed or deleted.</summary>
public sealed class OrderEvent : IInsertOnly
{
    public int Id { get; init; }

    public int OrderId { get; init; }

    public OrderEventType Type { get; init; }

    public OrderStatus? FromStatus { get; init; }

    public OrderStatus ToStatus { get; init; }

    public DateTimeOffset At { get; init; }

    public int By { get; init; }

    /// <summary>JSON with what the event changed, such as swapped units or the new total.</summary>
    public string? Data { get; init; }
}

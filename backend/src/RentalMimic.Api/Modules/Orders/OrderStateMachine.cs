using System.Globalization;

namespace RentalMimic.Api.Modules.Orders;

public enum OrderStatus
{
    Quote,
    Reserved,
    OnRent,
    Returned,
    Closed,
    Cancelled,
}

public enum OrderAction
{
    Edit,
    Confirm,
    CheckOut,
    CheckIn,
    Close,
    Cancel,
}

/// <summary>
/// The dates an order's rules depend on, all at the order's branch: today, the last day its quote
/// is valid, and the day of its pickup.
/// </summary>
public sealed record OrderDates(DateOnly Today, DateOnly QuoteValidUntil, DateOnly PickupDate);

/// <summary>The outcome of an action: the status it leads to, or why it is refused.</summary>
public abstract record OrderTransition
{
    private OrderTransition()
    {
    }

    public sealed record Allowed(OrderStatus To) : OrderTransition;

    /// <summary>Refused: 409 <c>INVALID_TRANSITION</c> with <paramref name="Reason"/> as its detail.</summary>
    public sealed record Refused(string Reason) : OrderTransition;
}

/// <summary>
/// The order rules of the design's M5 section. Pure: no database, no clock; the caller passes the
/// dates at the branch.
/// </summary>
public static class OrderStateMachine
{
    public const int QuoteValidDays = 14;

    /// <summary>The last day a quote made on <paramref name="today"/> (at its branch) is valid.</summary>
    public static DateOnly QuoteValidUntil(DateOnly today) => today.AddDays(QuoteValidDays);

    /// <summary>
    /// The outcome of <paramref name="action"/>. A check-in that leaves units out keeps the order
    /// on rent; the caller says so with <paramref name="unitsStillOut"/> (M8).
    /// </summary>
    public static OrderTransition Decide(OrderStatus status, OrderAction action, OrderDates dates, bool unitsStillOut = false)
    {
        ArgumentNullException.ThrowIfNull(dates);
        return (status, action) switch
        {
            (OrderStatus.Quote, OrderAction.Edit) => new OrderTransition.Allowed(OrderStatus.Quote),
            (OrderStatus.Quote, OrderAction.Confirm) when dates.Today > dates.QuoteValidUntil => new OrderTransition.Refused(
                $"The quote expired after {Format(dates.QuoteValidUntil)}. Edit it to price it again."),
            (OrderStatus.Quote, OrderAction.Confirm) when dates.Today > dates.PickupDate => new OrderTransition.Refused(
                $"The pickup date, {Format(dates.PickupDate)}, has passed. Edit the dates first."),
            (OrderStatus.Quote, OrderAction.Confirm) => new OrderTransition.Allowed(OrderStatus.Reserved),
            (OrderStatus.Quote, OrderAction.Cancel) => new OrderTransition.Allowed(OrderStatus.Cancelled),
            (OrderStatus.Reserved, OrderAction.Edit) => new OrderTransition.Allowed(OrderStatus.Reserved),
            (OrderStatus.Reserved, OrderAction.CheckOut) => dates.Today >= dates.PickupDate
                ? new OrderTransition.Allowed(OrderStatus.OnRent)
                : new OrderTransition.Refused($"The order can be checked out from {Format(dates.PickupDate)}."),
            (OrderStatus.Reserved, OrderAction.Cancel) => new OrderTransition.Allowed(OrderStatus.Cancelled),
            (OrderStatus.OnRent, OrderAction.CheckIn) => new OrderTransition.Allowed(unitsStillOut ? OrderStatus.OnRent : OrderStatus.Returned),
            (OrderStatus.Returned, OrderAction.Close) => new OrderTransition.Allowed(OrderStatus.Closed),
            _ => new OrderTransition.Refused($"{Describe(status)} cannot be {Past(action)}."),
        };
    }

    /// <summary>The actions <see cref="Decide"/> allows now, in the order of <see cref="OrderAction"/>.</summary>
    public static IReadOnlyList<OrderAction> AllowedActions(OrderStatus status, OrderDates dates) =>
        [.. Enum.GetValues<OrderAction>().Where(action => Decide(status, action, dates) is OrderTransition.Allowed)];

    public static string Describe(OrderStatus status) => status switch
    {
        OrderStatus.Quote => "A quote",
        OrderStatus.Reserved => "A reserved order",
        OrderStatus.OnRent => "An order on rent",
        OrderStatus.Returned => "A returned order",
        OrderStatus.Closed => "A closed order",
        OrderStatus.Cancelled => "A cancelled order",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    private static string Past(OrderAction action) => action switch
    {
        OrderAction.Edit => "edited",
        OrderAction.Confirm => "confirmed",
        OrderAction.CheckOut => "checked out",
        OrderAction.CheckIn => "checked in",
        OrderAction.Close => "closed",
        OrderAction.Cancel => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static string Format(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}

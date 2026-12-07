namespace RentalMimic.Api.Modules.Orders;

/// <summary>
/// Whether a customer may cancel an order online, and until when; or why not. <see cref="Until"/>
/// is set for every reserved online order, even once it has passed.
/// </summary>
public sealed record OnlineCancel(bool Allowed, DateTimeOffset? Until, string? Reason);

/// <summary>
/// The made-up company's rule for cancelling online (M13): a reserved order placed on the
/// storefront can be cancelled until 24 hours before its pickup. The 24 hours are elapsed time,
/// so across a change of daylight saving the cut-off's time on the branch's clock moves by an
/// hour. Pure: no clock, no database.
/// </summary>
public static class OnlineCancelRule
{
    public static readonly TimeSpan Notice = TimeSpan.FromHours(24);

    public const string CallTheBranch = "Call the branch to cancel or change it.";

    public static OnlineCancel Decide(OrderStatus status, OrderSource source, DateTimeOffset pickupAt, DateTimeOffset now)
    {
        if (status != OrderStatus.Reserved)
        {
            return new(false, null, "Only a reserved order can be cancelled.");
        }

        if (source != OrderSource.Online)
        {
            return new(false, null, $"This order was made with our staff. {CallTheBranch}");
        }

        var until = pickupAt - Notice;
        return now < until
            ? new(true, until, null)
            : new(false, until, $"It is less than 24 hours before the pickup. {CallTheBranch}");
    }
}

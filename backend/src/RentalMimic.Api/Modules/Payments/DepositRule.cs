namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// The made-up company's deposit for an online order (M14): 20% of the order's total, rounded to
/// the cent, at least 50 in the branch's currency and never more than the total, paid within
/// 30 minutes of placing the order, or the order is cancelled. A paid deposit is refunded in full
/// when its order is cancelled; a refund that fails is tried again from 1 minute, doubling to
/// 1 hour, 10 times, as the email outbox does.
/// </summary>
public static class DepositRule
{
    public const decimal Share = 0.20m;

    public const decimal Minimum = 50m;

    public static readonly TimeSpan PayWithin = TimeSpan.FromMinutes(30);

    public const string NotPaidInTime = "The deposit was not paid in time.";

    public const int MaxRefundAttempts = 10;

    public static readonly TimeSpan FirstRefundRetry = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan LongestRefundRetry = TimeSpan.FromHours(1);

    /// <summary>The deposit for <paramref name="total"/>; 0 for an order that costs nothing, which takes none.</summary>
    public static decimal For(decimal total)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        var share = Math.Round(total * Share, 2, MidpointRounding.AwayFromZero);
        return Math.Min(total, Math.Max(share, Minimum));
    }

    /// <summary>How long to wait after the <paramref name="attempts"/>th failed refund.</summary>
    public static TimeSpan RefundRetryAfter(int attempts)
    {
        var minutes = FirstRefundRetry.TotalMinutes * Math.Pow(2, Math.Clamp(attempts, 1, 30) - 1);
        return TimeSpan.FromMinutes(Math.Min(minutes, LongestRefundRetry.TotalMinutes));
    }
}

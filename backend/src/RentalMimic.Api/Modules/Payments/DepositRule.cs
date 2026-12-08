namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// The made-up company's deposit for an online order (M14): 20% of the order's total, rounded to
/// the cent, at least 50 in the branch's currency and never more than the total, paid within
/// 30 minutes of placing the order.
/// </summary>
public static class DepositRule
{
    public const decimal Share = 0.20m;

    public const decimal Minimum = 50m;

    public static readonly TimeSpan PayWithin = TimeSpan.FromMinutes(30);

    /// <summary>The deposit for <paramref name="total"/>; 0 for an order that costs nothing, which takes none.</summary>
    public static decimal For(decimal total)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        var share = Math.Round(total * Share, 2, MidpointRounding.AwayFromZero);
        return Math.Min(total, Math.Max(share, Minimum));
    }
}

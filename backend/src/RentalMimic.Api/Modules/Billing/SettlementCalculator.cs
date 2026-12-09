namespace RentalMimic.Api.Modules.Billing;

/// <summary>What the balance of an order is made of (M16), all in the order's currency.</summary>
/// <param name="OrderTotal">The order's total (M5), with tax.</param>
/// <param name="Charges">The totals of the order's charges, with tax.</param>
/// <param name="DepositPaid">The deposit when it is paid; zero when there is none or it is not paid.</param>
/// <param name="Payments">What the customer paid at the branch.</param>
/// <param name="Refunds">What the branch gave back.</param>
public sealed record SettlementInput(
    decimal OrderTotal,
    IReadOnlyCollection<decimal> Charges,
    decimal DepositPaid,
    decimal Payments,
    decimal Refunds);

/// <summary>
/// The money rules of settling an order (the design's M16 section). Pure: no database, no clock.
/// A positive balance is what the customer owes; a negative one is what the branch owes the
/// customer; zero is settled.
/// </summary>
public static class SettlementCalculator
{
    /// <summary>The largest net amount of one charge.</summary>
    public const decimal MaxCharge = 100_000m;

    /// <summary>A charge's tax: its net amount times the order's tax rate, half away from zero, to the cent.</summary>
    public static decimal TaxOf(decimal net, decimal taxRate) =>
        Math.Round(net * taxRate, 2, MidpointRounding.AwayFromZero);

    /// <summary><c>Total + Charges − Deposit − Payments + Refunds</c>.</summary>
    public static decimal Balance(SettlementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.OrderTotal + input.Charges.Sum() - input.DepositPaid - input.Payments + input.Refunds;
    }

    /// <summary>The most a payment can be: the balance while it is positive, otherwise nothing.</summary>
    public static decimal MaxPayment(decimal balance) => Math.Max(balance, 0m);

    /// <summary>The most a refund can be: the size of the balance while it is negative, otherwise nothing.</summary>
    public static decimal MaxRefund(decimal balance) => Math.Max(-balance, 0m);
}

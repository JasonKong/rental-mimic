namespace RentalMimic.Api.Modules.Billing;

/// <summary>What the balance of an order is made of (M16), all in the order's currency.</summary>
/// <param name="OrderTotal">The order's total (M5), with tax.</param>
/// <param name="Charges">The totals of the order's charges, with tax.</param>
/// <param name="DepositPaid">The deposit when it is paid; zero when there is none or it is not paid.</param>
/// <param name="Payments">What the customer paid at the branch.</param>
/// <param name="Refunds">What the branch gave back.</param>
/// <param name="Credited">The totals of the invoice's credit notes (M21); zero while there is no invoice.</param>
public sealed record SettlementInput(
    decimal OrderTotal,
    IReadOnlyCollection<decimal> Charges,
    decimal DepositPaid,
    decimal Payments,
    decimal Refunds,
    decimal Credited = 0m);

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

    /// <summary>
    /// <c>Total + Charges − Credited − Deposit − Payments + Refunds</c>: the balance of an open
    /// order, and what <see cref="ClosedBalance"/> and <see cref="WrittenOff"/> read for a closed one.
    /// </summary>
    public static decimal Balance(SettlementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.OrderTotal + input.Charges.Sum() - input.Credited - input.DepositPaid - input.Payments + input.Refunds;
    }

    /// <summary>
    /// The balance of a closed, invoiced order (M21): only what the branch owes back. What would
    /// still be owed to the branch was written off when it closed.
    /// </summary>
    public static decimal ClosedBalance(decimal net) => Math.Min(net, 0m);

    /// <summary>
    /// What is still written off of a closed order (M21): a credit note reduces a debt that was
    /// never paid before any money is given back.
    /// </summary>
    public static decimal WrittenOff(decimal net) => Math.Max(net, 0m);

    /// <summary>The most a payment can be: the balance while it is positive, otherwise nothing.</summary>
    public static decimal MaxPayment(decimal balance) => Math.Max(balance, 0m);

    /// <summary>The most a refund can be: the size of the balance while it is negative, otherwise nothing.</summary>
    public static decimal MaxRefund(decimal balance) => Math.Max(-balance, 0m);
}

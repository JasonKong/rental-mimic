namespace RentalMimic.Api.Modules.Reports;

/// <summary>What a repair cost, what the customer was charged for the damage, and what the company bore (M20). Amounts are before tax.</summary>
public readonly record struct RepairRecovery(decimal Cost, decimal Charged, decimal Recovered, decimal NotRecovered);

/// <summary>
/// Sets a repair's cost against the damage charges (M16) of its order that name its unit. Pure:
/// no <c>DbContext</c>, no clock. A repair with no cost has nothing to recover, a repair with no
/// charge recovers nothing, and what is recovered never exceeds the cost or the charge, so the
/// company's loss is never negative.
/// </summary>
public static class RepairRecoveryCalculator
{
    public static RepairRecovery Of(decimal? cost, IEnumerable<decimal> damageChargesNet)
    {
        var spent = Math.Max(0m, cost ?? 0m);
        var charged = damageChargesNet.Sum();
        var recovered = Math.Min(spent, Math.Max(0m, charged));
        return new RepairRecovery(spent, charged, recovered, spent - recovered);
    }
}

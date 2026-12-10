using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Reports;

namespace RentalMimic.UnitTests.Reports;

/// <summary>The design's M20 rules for setting a repair's cost against the damage charged to the customer.</summary>
public sealed class RepairRecoveryCalculatorTests
{
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(2000);

    private static Gen<decimal> Money() => Gen.Choose(0, 1_000_000).Select(cents => cents / 100m);

    private static Gen<decimal?> Cost() => Gen.Frequency(
        (1, Gen.Constant<decimal?>(null)),
        (4, Money().Select(m => (decimal?)m)));

    private static Gen<decimal[]> Charges() => Gen.Choose(0, 4).SelectMany(n => Gen.ArrayOf(Money(), n));

    private static Gen<(decimal? Cost, decimal[] Charges)> Case() => Cost().SelectMany(c => Charges().Select(ch => (c, ch)));

    [Fact]
    public void A_charge_that_covers_the_cost_leaves_nothing_unrecovered()
    {
        var result = RepairRecoveryCalculator.Of(150m, [100m, 80m]);

        Assert.Equal(new RepairRecovery(150m, 180m, 150m, 0m), result);
    }

    [Fact]
    public void A_smaller_charge_leaves_the_rest_with_the_company()
    {
        var result = RepairRecoveryCalculator.Of(150m, [100m]);

        Assert.Equal(new RepairRecovery(150m, 100m, 100m, 50m), result);
    }

    [Fact]
    public void A_repair_with_no_cost_or_no_charge_recovers_nothing()
    {
        Assert.Equal(new RepairRecovery(0m, 100m, 0m, 0m), RepairRecoveryCalculator.Of(null, [100m]));
        Assert.Equal(new RepairRecovery(150m, 0m, 0m, 150m), RepairRecoveryCalculator.Of(150m, []));
    }

    [Fact]
    public void What_is_recovered_never_exceeds_the_cost_or_the_charge()
    {
        Prop.ForAll(Case().ToArbitrary(), c =>
        {
            var r = RepairRecoveryCalculator.Of(c.Cost, c.Charges);
            return r.Recovered <= r.Cost && r.Recovered <= r.Charged && r.Recovered >= 0m;
        }).Check(Runs);
    }

    [Fact]
    public void Recovered_plus_unrecovered_is_the_cost()
    {
        Prop.ForAll(Case().ToArbitrary(), c =>
        {
            var r = RepairRecoveryCalculator.Of(c.Cost, c.Charges);
            return r.Recovered + r.NotRecovered == r.Cost && r.NotRecovered >= 0m;
        }).Check(Runs);
    }

    [Fact]
    public void A_larger_charge_never_lowers_what_is_recovered()
    {
        var gen = Case().SelectMany(c => Money().Select(extra => (c.Cost, c.Charges, extra)));

        Prop.ForAll(gen.ToArbitrary(), c =>
            RepairRecoveryCalculator.Of(c.Cost, [.. c.Charges, c.extra]).Recovered >= RepairRecoveryCalculator.Of(c.Cost, c.Charges).Recovered)
            .Check(Runs);
    }

    [Fact]
    public void A_repair_with_no_cost_has_nothing_to_recover()
    {
        Prop.ForAll(Charges().ToArbitrary(), charges =>
        {
            var r = RepairRecoveryCalculator.Of(null, charges);
            return r.Recovered == 0m && r.NotRecovered == 0m;
        }).Check(Runs);
    }
}

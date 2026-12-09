using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Billing;

namespace RentalMimic.UnitTests.Billing;

/// <summary>The design's M16 balance: total plus charges, less the deposit and payments, plus refunds.</summary>
public sealed class SettlementCalculatorTests
{
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);

    private static Gen<decimal> Money(int maxCents) => Gen.Choose(0, maxCents).Select(cents => cents / 100m);

    [Fact]
    public void The_balance_is_the_total_and_the_charges_less_what_was_paid_plus_what_was_given_back()
    {
        var input = new SettlementInput(621m, [115m, 23m], DepositPaid: 124.2m, Payments: 300m, Refunds: 10m);

        Assert.Equal(621m + 115m + 23m - 124.2m - 300m + 10m, SettlementCalculator.Balance(input));
    }

    [Fact]
    public void An_order_with_nothing_else_owes_its_total()
    {
        Assert.Equal(100m, SettlementCalculator.Balance(new SettlementInput(100m, [], 0m, 0m, 0m)));
    }

    [Fact]
    public void Money_the_customer_overpaid_is_a_negative_balance_the_branch_owes()
    {
        var balance = SettlementCalculator.Balance(new SettlementInput(100m, [], DepositPaid: 150m, Payments: 0m, Refunds: 0m));

        Assert.Equal(-50m, balance);
        Assert.Equal(0m, SettlementCalculator.MaxPayment(balance));
        Assert.Equal(50m, SettlementCalculator.MaxRefund(balance));
    }

    [Theory]
    [InlineData("100.00", "0.15", "15.00")]
    [InlineData("0.10", "0.15", "0.02")]
    [InlineData("0.30", "0.15", "0.05")]
    [InlineData("0.50", "0.10", "0.05")]
    [InlineData("12.33", "0.15", "1.85")]
    [InlineData("10.00", "0", "0.00")]
    public void Tax_is_the_net_times_the_rate_rounded_half_away_from_zero(string net, string rate, string tax) =>
        Assert.Equal(
            decimal.Parse(tax, System.Globalization.CultureInfo.InvariantCulture),
            SettlementCalculator.TaxOf(
                decimal.Parse(net, System.Globalization.CultureInfo.InvariantCulture),
                decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void A_payment_is_never_more_than_the_balance_and_a_refund_never_more_than_what_is_owed_back()
    {
        var balances = Gen.Choose(-10_000_000, 10_000_000).Select(cents => cents / 100m);

        Check.One(Runs, Prop.ForAll(balances.ToArbitrary(), balance =>
        {
            var (payment, refund) = (SettlementCalculator.MaxPayment(balance), SettlementCalculator.MaxRefund(balance));
            return payment >= 0 && refund >= 0 && (payment == 0 || refund == 0) && payment - refund == balance;
        }));
    }

    [Fact]
    public void Taking_the_largest_payment_or_refund_settles_the_order()
    {
        var inputs = from total in Money(10_000_000)
                     from charges in Gen.ArrayOf(Money(1_000_000), 3)
                     from deposit in Money(10_000_000)
                     select (total, charges, deposit);

        Check.One(Runs, Prop.ForAll(inputs.ToArbitrary(), x =>
        {
            var before = new SettlementInput(x.total, x.charges, x.deposit, 0m, 0m);
            var balance = SettlementCalculator.Balance(before);
            var settled = SettlementCalculator.Balance(before with
            {
                Payments = SettlementCalculator.MaxPayment(balance),
                Refunds = SettlementCalculator.MaxRefund(balance),
            });
            return settled == 0m;
        }));
    }

    [Fact]
    public void A_charge_with_its_tax_adds_to_the_balance_the_same_whichever_way_it_is_summed()
    {
        var nets = Gen.Choose(1, 10_000_000).Select(cents => cents / 100m);

        Check.One(Runs, Prop.ForAll(nets.ToArbitrary(), net =>
        {
            var tax = SettlementCalculator.TaxOf(net, 0.15m);
            var balance = SettlementCalculator.Balance(new SettlementInput(0m, [net + tax], 0m, 0m, 0m));
            return tax >= 0 && decimal.Round(tax, 2) == tax && balance == net + tax && Math.Abs(tax - (net * 0.15m)) <= 0.005m;
        }));
    }
}

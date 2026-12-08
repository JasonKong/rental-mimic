using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Payments;

namespace RentalMimic.UnitTests.Payments;

/// <summary>The design's M14 deposit: 20% of the total, rounded to the cent, at least 50, never more than the total.</summary>
public sealed class DepositRuleTests
{
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);

    [Theory]
    [InlineData("1000.00", "200.00")]
    [InlineData("543.38", "108.68")]
    [InlineData("1000.03", "200.01")]
    [InlineData("1000.02", "200.00")]
    public void It_is_a_fifth_of_the_total_rounded_to_the_cent(string total, string deposit) =>
        Assert.Equal(decimal.Parse(deposit, System.Globalization.CultureInfo.InvariantCulture), DepositRule.For(decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(100)]
    [InlineData(249.99)]
    [InlineData(250)]
    public void It_is_at_least_50(decimal total) => Assert.Equal(50m, DepositRule.For(total));

    [Theory]
    [InlineData(49.99)]
    [InlineData(30.5)]
    [InlineData(0.01)]
    public void A_total_below_the_minimum_is_all_deposit(decimal total) => Assert.Equal(total, DepositRule.For(total));

    [Fact]
    public void An_order_that_costs_nothing_takes_none_and_a_negative_total_is_a_bug()
    {
        Assert.Equal(0m, DepositRule.For(0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => DepositRule.For(-0.01m));
    }

    [Fact]
    public void Any_total_in_cents_gives_a_deposit_in_cents_between_the_minimum_and_the_total()
    {
        var totals = Gen.Choose(0, 100_000_000).Select(cents => cents / 100m);

        Check.One(Runs, Prop.ForAll(totals.ToArbitrary(), total =>
        {
            var deposit = DepositRule.For(total);
            return deposit <= total
                && deposit >= Math.Min(total, DepositRule.Minimum)
                && deposit >= total * DepositRule.Share - 0.005m
                && decimal.Round(deposit, 2) == deposit;
        }));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(9, 60)]
    [InlineData(40, 60)]
    public void A_failed_refund_is_tried_again_from_a_minute_doubling_to_an_hour(int attempts, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), DepositRule.RefundRetryAfter(attempts));
    }
}

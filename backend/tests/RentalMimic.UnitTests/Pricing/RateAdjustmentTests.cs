using System.Globalization;
using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.UnitTests.Pricing;

/// <summary>The price list editor's "+x %", done on the server.</summary>
public sealed class RateAdjustmentTests
{
    public static TheoryData<string, string, string> Adjustments() => new()
    {
        // percent, rate,     adjusted
        { "10",     "180.00", "198.00" },
        { "2.5",    "99.99",  "102.49" },
        { "-10",    "180.00", "162.00" },
        { "-50",    "0.01",   "0.01" },
        { "-50",    "0.03",   "0.02" },
        { "0",      "123.45", "123.45" },
        { "100",    "0.05",   "0.10" },
        { "33.33",  "100.00", "133.33" },
        { "0.5",    "0.99",   "0.99" },
        { "0.5",    "1.00",   "1.01" },
    };

    [Theory]
    [MemberData(nameof(Adjustments))]
    public void Each_rate_is_scaled_and_rounded_to_cents_half_away_from_zero(string percent, string rate, string adjusted)
    {
        var amount = D(rate);

        var result = RateAdjustment.Apply(new ProductRateCard(amount, amount, amount, amount, amount), D(percent));

        Assert.Equal(new ProductRateCard(D(adjusted), D(adjusted), D(adjusted), D(adjusted), D(adjusted)), result);
    }

    [Fact]
    public void No_half_day_rate_stays_none_and_a_zero_minimum_stays_zero()
    {
        var result = RateAdjustment.Apply(new ProductRateCard(null, 180m, 720m, 2160m, 0m), 10m);

        Assert.Equal(new ProductRateCard(null, 198m, 792m, 2376m, 0m), result);
    }

    [Theory]
    [InlineData("-50.01")]
    [InlineData("100.01")]
    [InlineData("1.234")]
    public void Percentages_outside_minus_50_to_100_in_hundredths_are_refused(string percent) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RateAdjustment.Apply(new ProductRateCard(null, 1m, 1m, 1m, 0m), D(percent)));

    [Fact]
    public void Adjusted_rates_still_keep_the_price_list_rules()
    {
        var cases =
            from day in Gen.Choose(1, 1_000_000)
            from halfDayShare in Gen.Choose(0, 100)
            from week in Gen.Choose(1, 5_000_000)
            from month in Gen.Choose(1, 20_000_000)
            from minimum in Gen.Choose(0, 2_000_000)
            from percent in Gen.Choose(-5000, 10000)
            select (Rates: new ProductRateCard(
                    halfDayShare == 0 ? null : Math.Max(1, day * halfDayShare / 100) / 100m, day / 100m, week / 100m, month / 100m, minimum / 100m),
                Percent: percent / 100m);

        Check.One(Config.QuickThrowOnFailure.WithMaxTest(1000), Prop.ForAll(cases.ToArbitrary(), c =>
        {
            var r = RateAdjustment.Apply(c.Rates, c.Percent);
            decimal[] positive = [r.DayRate, r.WeekRate, r.MonthRate];
            return positive.All(a => a >= 0.01m && decimal.Round(a, 2) == a)
                && r.MinimumCharge >= 0 && decimal.Round(r.MinimumCharge, 2) == r.MinimumCharge
                && (r.HalfDayRate is null) == (c.Rates.HalfDayRate is null)
                && (r.HalfDayRate is not { } half || (half >= 0.01m && half <= r.DayRate));
        }));
    }

    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
}

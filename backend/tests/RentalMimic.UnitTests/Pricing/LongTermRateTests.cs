using System.Globalization;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.UnitTests.Pricing;

/// <summary>
/// The long-term rate of the design's M9 section: a rate per 28 days for hires of 84 chargeable
/// days or more, and a shorter hire never costs more than 84 days at it.
/// </summary>
public sealed class LongTermRateTests
{
    private static readonly DateTime Pickup = new(2027, 3, 2, 8, 0, 0);

    /// <summary>The design's example rates, with a long-term month at 1,800: 84 days cost 5,400.</summary>
    private static readonly ProductRateCard Rates = new(null, 180m, 720m, 2160m, 0m, LongTermRate: 1800m);

    private static PricedLine Price(int days, ProductRateCard? rates = null, int quantity = 1) =>
        PriceCalculator.Calculate(new PricingInput(
            Pickup, Pickup.AddDays(days).Add(PriceCalculator.GracePeriod), [new PricingLine(1, quantity, rates ?? Rates)], 0m, 0m)).Lines[0];

    private static string Working(PricedLine line) => PriceCalculatorTests.Describe(line.Units);

    public static TheoryData<string, int, string, AppliedRate, string, string> Hires() => new()
    {
        // rule,                                                      days, week,    rate,                 charge,    working
        { "long-term: 84 days are three long-term months",             84, "720",   AppliedRate.LongTerm, "5400.00", "3 × long-term month" },
        { "long-term: 85 days add a day",                              85, "720",   AppliedRate.LongTerm, "5580.00", "3 × long-term month, 1 × day" },
        { "long-term: 91 days add a week",                             91, "720",   AppliedRate.LongTerm, "6120.00", "3 × long-term month, 1 × week" },
        { "long-term: 83 days cost no more than 84",                   83, "720",   AppliedRate.LongTerm, "5400.00", "3 × long-term month" },
        { "long-term: 70 days are capped at 84 days' charge",          70, "720",   AppliedRate.LongTerm, "5400.00", "3 × long-term month" },
        { "long-term: 63 days cost less than the cap",                 63, "720",   AppliedRate.Standard, "5040.00", "2 × month, 1 × week" },
        { "long-term: cheap weeks beat long-term months at 84 days",   84, "400",   AppliedRate.Standard, "4800.00", "12 × week" },
        { "long-term: cheap weeks below the cap at 83 days",           83, "400",   AppliedRate.Standard, "4800.00", "12 × week" },
        { "long-term: cheap weeks beat them at 85 days too",           85, "400",   AppliedRate.Standard, "4980.00", "12 × week, 1 × day" },
        { "long-term: a tie with the weeks leaves the weeks",          84, "450",   AppliedRate.Standard, "5400.00", "12 × week" },
    };

    [Theory]
    [MemberData(nameof(Hires))]
    public void A_long_hire_costs_the_cheapest_combination_with_long_term_months(
        string rule, int days, string week, AppliedRate rate, string charge, string working)
    {
        var line = Price(days, Rates with { WeekRate = decimal.Parse(week, CultureInfo.InvariantCulture) });

        Assert.True(
            (days, rate, decimal.Parse(charge, CultureInfo.InvariantCulture), working)
                == (line.Time.Days, line.Rate, line.RentalCharge, Working(line)),
            $"{rule}: got {line.Time.Days} days, {line.Rate} at {line.RentalCharge}, {Working(line)}");
    }

    [Fact]
    public void A_long_term_rate_equal_to_the_month_rate_leaves_the_standard_working()
    {
        var line = Price(84, Rates with { LongTermRate = 2160m });

        Assert.Equal((AppliedRate.Standard, 6480m), (line.Rate, line.RentalCharge));
        Assert.Equal([new ChargeUnitCount(ChargeUnit.Month, 3, 2160m)], line.Units);
    }

    [Fact]
    public void A_product_without_a_long_term_rate_costs_its_months()
    {
        var line = Price(84, Rates with { LongTermRate = null });

        Assert.Equal((AppliedRate.Standard, 6480m), (line.Rate, line.RentalCharge));
    }

    [Fact]
    public void A_half_day_is_long_term_only_when_a_single_day_would_cost_less()
    {
        // 84 days at 40 cost 120, more than the half day; at 30 they cost 90, which caps a
        // single day, and a half day never costs more than a single day.
        PricedLine HalfDay(decimal longTerm) => PriceCalculator.Calculate(new PricingInput(
            Pickup, Pickup.AddHours(4), [new PricingLine(1, 1, Rates with { HalfDayRate = 100m, LongTermRate = longTerm })], 0m, 0m)).Lines[0];

        Assert.Equal((true, AppliedRate.Standard, 100m), (HalfDay(40m).Time.IsHalfDay, HalfDay(40m).Rate, HalfDay(40m).RentalCharge));
        Assert.Equal((true, AppliedRate.LongTerm, 90m), (HalfDay(30m).Time.IsHalfDay, HalfDay(30m).Rate, HalfDay(30m).RentalCharge));
        Assert.Equal((AppliedRate.LongTerm, 90m), (Price(1, Rates with { HalfDayRate = 100m, LongTermRate = 30m }).Rate, Price(1, Rates with { HalfDayRate = 100m, LongTermRate = 30m }).RentalCharge));
    }

    [Fact]
    public void A_weekend_wins_a_tie_with_the_long_term_cap()
    {
        // Friday 12:00 to Monday 12:00: three days cost 540, the weekend 399.99, and 84 days at
        // the long-term rate 399.99 too.
        var rates = Rates with { WeekendRate = 399.99m, LongTermRate = 133.33m };
        var line = PriceCalculator.Calculate(new PricingInput(
            new DateTime(2027, 3, 5, 12, 0, 0), new DateTime(2027, 3, 8, 12, 0, 0), [new PricingLine(1, 1, rates)], 0m, 0m)).Lines[0];

        Assert.Equal((AppliedRate.Weekend, 399.99m), (line.Rate, line.RentalCharge));
    }

    [Fact]
    public void The_minimum_charge_and_the_discount_apply_after_the_long_term_rate()
    {
        var line = PriceCalculator.Calculate(new PricingInput(
            Pickup, Pickup.AddDays(84).Add(PriceCalculator.GracePeriod), [new PricingLine(1, 2, Rates with { MinimumCharge = 6000m })], 10m, 0m)).Lines[0];

        Assert.Equal((AppliedRate.LongTerm, 5400m, true, 12000m, 1200m), (line.Rate, line.RentalCharge, line.MinimumChargeApplied, line.Gross, line.Discount));
    }

    [Fact]
    public void Each_part_of_a_line_is_long_term_or_not_on_its_own()
    {
        var line = PriceCalculator.Calculate(new PricingInput(
            Pickup,
            Pickup.AddDays(90),
            [new PricingLine(1, 2, Rates, [new PricingPart(1, Pickup.AddDays(30)), new PricingPart(1, Pickup.AddDays(90))])],
            0m,
            0m)).Lines[0];

        Assert.Equal([AppliedRate.Standard, AppliedRate.LongTerm], line.Parts.Select(p => p.Rate));
        Assert.Equal(AppliedRate.LongTerm, line.Rate);
    }
}

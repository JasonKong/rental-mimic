using System.Globalization;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.UnitTests.Pricing;

/// <summary>
/// The weekend rate of the design's M9 section: a hire inside one window, from 12:00 on a Friday to
/// 12:00 on the Monday after, on the branch's wall clock, costs at most the weekend rate per unit.
/// </summary>
public sealed class WeekendRateTests
{
    /// <summary>The design's example rates, with a weekend at 400: three days cost 540.</summary>
    private static readonly ProductRateCard Rates = new(null, 180m, 720m, 2160m, 0m, WeekendRate: 400m);

    private static DateTime At(string local) => DateTime.Parse(local, CultureInfo.InvariantCulture);

    private static PricedLine Price(string pickup, string returnAt, ProductRateCard? rates = null, int quantity = 1) =>
        PriceCalculator.Calculate(new PricingInput(At(pickup), At(returnAt), [new PricingLine(1, quantity, rates ?? Rates)], 0m, 0m)).Lines[0];

    public static TheoryData<string, string, string, AppliedRate, string> Windows() => new()
    {
        // rule,                                                        pickup,              return,              rate,                charge
        { "weekend: Friday 12:00 to Monday 12:00",                       "2027-03-05 12:00", "2027-03-08 12:00", AppliedRate.Weekend,  "400.00" },
        { "weekend: a pickup at 11:59 on Friday is before the window",   "2027-03-05 11:59", "2027-03-08 12:00", AppliedRate.Standard, "540.00" },
        { "weekend: a return at 13:00 on Monday is inside the grace",    "2027-03-05 12:00", "2027-03-08 13:00", AppliedRate.Weekend,  "400.00" },
        { "weekend: a return at 13:01 on Monday is after it",            "2027-03-05 12:00", "2027-03-08 13:01", AppliedRate.Standard, "720.00" },
        { "weekend: a pickup on Saturday is inside the window",          "2027-03-06 08:00", "2027-03-08 13:00", AppliedRate.Weekend,  "400.00" },
        { "weekend: a pickup on Thursday is not",                        "2027-03-04 12:00", "2027-03-07 12:00", AppliedRate.Standard, "540.00" },
        { "weekend: Saturday to Sunday costs its days when cheaper",     "2027-03-06 09:00", "2027-03-07 10:00", AppliedRate.Standard, "180.00" },
        { "weekend: two days are cheaper than the weekend here",         "2027-03-06 09:00", "2027-03-08 10:00", AppliedRate.Standard, "360.00" },
        { "weekend: a pickup at 12:00 on Monday is after the window",    "2027-03-08 12:00", "2027-03-08 13:00", AppliedRate.Standard, "180.00" },
        { "weekend: Friday to the next Friday spans two windows",        "2027-03-05 12:00", "2027-03-12 12:00", AppliedRate.Standard, "720.00" },

        // New Zealand daylight saving ends at 3 am on Sunday 4 April 2027 and starts at 2 am on
        // Sunday 26 September 2027: the window is still Friday 12:00 to Monday 12:00 on the clock.
        { "weekend: the window across the end of daylight saving",       "2027-04-02 12:00", "2027-04-05 13:00", AppliedRate.Weekend,  "400.00" },
        { "weekend: and after it, across the end of daylight saving",    "2027-04-02 12:00", "2027-04-05 13:01", AppliedRate.Standard, "720.00" },
        { "weekend: the window across the start of daylight saving",     "2027-09-24 12:00", "2027-09-27 13:00", AppliedRate.Weekend,  "400.00" },
        { "weekend: and after it, across the start of daylight saving",  "2027-09-24 12:00", "2027-09-27 13:01", AppliedRate.Standard, "720.00" },
    };

    [Theory]
    [MemberData(nameof(Windows))]
    public void A_hire_inside_one_weekend_window_costs_at_most_the_weekend_rate(
        string rule, string pickup, string returnAt, AppliedRate rate, string charge)
    {
        var line = Price(pickup, returnAt);

        Assert.True(
            (rate, decimal.Parse(charge, CultureInfo.InvariantCulture)) == (line.Rate, line.RentalCharge),
            $"{rule}: got {line.Rate} at {line.RentalCharge}");
        Assert.Equal(rate == AppliedRate.Weekend, line.Units is [{ Unit: ChargeUnit.Weekend, Count: 1, Rate: 400m }]);
    }

    [Fact]
    public void A_weekend_rate_that_costs_the_same_as_the_days_leaves_the_days()
    {
        var line = Price("2027-03-05 12:00", "2027-03-08 12:00", Rates with { WeekendRate = 540m });

        Assert.Equal((AppliedRate.Standard, 540m), (line.Rate, line.RentalCharge));
        Assert.Equal([new ChargeUnitCount(ChargeUnit.Day, 3, 180m)], line.Units);
    }

    [Fact]
    public void A_product_without_a_weekend_rate_costs_its_days()
    {
        var line = Price("2027-03-05 12:00", "2027-03-08 12:00", Rates with { WeekendRate = null });

        Assert.Equal((AppliedRate.Standard, 540m), (line.Rate, line.RentalCharge));
    }

    [Fact]
    public void A_half_day_inside_the_window_costs_the_half_day()
    {
        // The weekend rate is at least the day rate, so it never competes with a half day.
        var line = Price("2027-03-06 09:00", "2027-03-06 13:00", Rates with { HalfDayRate = 100m, WeekendRate = 180m });

        Assert.Equal((true, AppliedRate.Standard, 100m), (line.Time.IsHalfDay, line.Rate, line.RentalCharge));
    }

    [Fact]
    public void The_minimum_charge_applies_after_the_weekend_rate()
    {
        var line = Price("2027-03-05 12:00", "2027-03-08 12:00", Rates with { MinimumCharge = 500m }, quantity: 2);

        Assert.Equal((AppliedRate.Weekend, 400m, true, 1000m), (line.Rate, line.RentalCharge, line.MinimumChargeApplied, line.Gross));
    }

    [Fact]
    public void The_weekend_unit_counts_three_days_and_keeps_the_chargeable_time()
    {
        var line = Price("2027-03-05 12:00", "2027-03-08 13:00");

        Assert.Equal(ChargeableTime.OfDays(3), line.Time);
        Assert.Equal(3, line.Units.Sum(u => u.Count * PriceCalculatorTests.DaysOf(u.Unit)));
    }

    [Fact]
    public void Each_part_of_a_line_is_inside_or_outside_the_window_on_its_own()
    {
        var line = PriceCalculator.Calculate(new PricingInput(
            At("2027-03-05 12:00"),
            At("2027-03-09 12:00"),
            [new PricingLine(1, 2, Rates, [new PricingPart(1, At("2027-03-08 12:30")), new PricingPart(1, At("2027-03-09 12:00"))])],
            0m,
            0m)).Lines[0];

        Assert.Equal(
            [(AppliedRate.Weekend, 400m), (AppliedRate.Standard, 720m)],
            line.Parts.Select(p => (p.Rate, p.RentalCharge)));
        Assert.Equal((AppliedRate.Standard, 1120m), (line.Rate, line.Gross));
    }

    [Fact]
    public void The_window_is_found_from_the_pickup_on_any_day_of_the_week()
    {
        // From Friday 12:00 to Monday 12:00, a pickup opens the window that holds it.
        var pickups = Enumerable.Range(0, 7 * 24).Select(h => At("2027-03-01 00:30").AddHours(h));

        Assert.All(pickups, pickup => Assert.Equal(
            pickup.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
                || (pickup.DayOfWeek == DayOfWeek.Friday && pickup.Hour >= 12)
                || (pickup.DayOfWeek == DayOfWeek.Monday && pickup.Hour < 12),
            PriceCalculator.IsWeekendHire(pickup, pickup.AddMinutes(30))));
    }
}

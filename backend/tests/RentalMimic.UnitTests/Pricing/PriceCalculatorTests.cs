using System.Globalization;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.UnitTests.Pricing;

/// <summary>The pricing rules of the design's M4 section, by name and step.</summary>
public sealed class PriceCalculatorTests
{
    private static readonly DateTime Pickup = new(2027, 3, 1, 8, 0, 0);

    /// <summary>The design's example: a week costs four days and a month twelve.</summary>
    private static readonly ProductRateCard Example = new(null, 180m, 720m, 2160m, 0m);

    private static DateTime After(string duration) => Pickup + TimeSpan.Parse(duration, CultureInfo.InvariantCulture);

    public static TheoryData<string, string, bool, bool, int> ChargeableTimes() => new()
    {
        // rule,                                                   duration,     half-day rate, half day, days
        { "chargeable time 2: 25 hours less the grace is one day", "1.01:00",   false,         false,    1 },
        { "chargeable time 2: a minute past the grace is two days", "1.01:01",  false,         false,    2 },
        { "chargeable time 2: 49 hours is two days",               "2.01:00",   false,         false,    2 },
        { "chargeable time 2: a week and the grace is seven days", "7.01:00",   false,         false,    7 },
        { "chargeable time 3: 5 hours is a half day",              "05:00",     true,          true,     0 },
        { "chargeable time 3: a minute more is a day",             "05:01",     true,          false,    1 },
        { "chargeable time 3: inside the grace is a half day",     "00:30",     true,          true,     0 },
        { "chargeable time 3: no half-day rate means a day",       "02:00",     false,         false,    1 },
        { "chargeable time 4: ten minutes is still one day",       "00:10",     false,         false,    1 },
        { "chargeable time 4: just over a day is two",             "1.01:01",   true,          false,    2 },
    };

    [Theory]
    [MemberData(nameof(ChargeableTimes))]
    public void Chargeable_time_takes_off_the_grace_period_then_bills_a_half_day_or_whole_days(
        string rule, string duration, bool hasHalfDayRate, bool isHalfDay, int days)
    {
        var time = PriceCalculator.ChargeableTimeFor(Pickup, After(duration), hasHalfDayRate);

        Assert.True(new ChargeableTime(isHalfDay, days) == time, $"{rule}: got {time}");
    }

    [Theory]
    [InlineData("00:00")]
    [InlineData("-00:01")]
    public void Chargeable_time_1_needs_the_return_after_the_pickup(string duration) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PriceCalculator.ChargeableTimeFor(Pickup, After(duration), false));

    [Fact]
    public void Chargeable_time_1_is_measured_on_the_wall_clock_when_daylight_saving_ends()
    {
        // New Zealand daylight saving ends at 3 am on Sunday 4 April 2027: 08:00 Saturday to
        // 09:00 Sunday is 25 hours on the wall clock but 26 real hours.
        const string zone = "Pacific/Auckland";
        var pickup = BranchTime.ToInstant(new DateTime(2027, 4, 3, 8, 0, 0), zone)!.Value;
        var dropOff = BranchTime.ToInstant(new DateTime(2027, 4, 4, 9, 0, 0), zone)!.Value;

        var time = PriceCalculator.ChargeableTimeFor(
            BranchTime.AtBranch(pickup, zone).DateTime, BranchTime.AtBranch(dropOff, zone).DateTime, hasHalfDayRate: false);

        Assert.Equal(TimeSpan.FromHours(26), dropOff - pickup);
        Assert.Equal(ChargeableTime.OfDays(1), time);
    }

    [Fact]
    public void Chargeable_time_1_is_measured_on_the_wall_clock_when_daylight_saving_starts()
    {
        // It starts at 2 am on Sunday 26 September 2027: 08:00 Saturday to 09:01 Sunday is 25
        // hours and a minute on the wall clock but only 24 hours and a minute in real time.
        const string zone = "Pacific/Auckland";
        var pickup = BranchTime.ToInstant(new DateTime(2027, 9, 25, 8, 0, 0), zone)!.Value;
        var dropOff = BranchTime.ToInstant(new DateTime(2027, 9, 26, 9, 1, 0), zone)!.Value;

        var time = PriceCalculator.ChargeableTimeFor(
            BranchTime.AtBranch(pickup, zone).DateTime, BranchTime.AtBranch(dropOff, zone).DateTime, hasHalfDayRate: false);

        Assert.Equal(TimeSpan.FromMinutes(24 * 60 + 1), dropOff - pickup);
        Assert.Equal(ChargeableTime.OfDays(2), time);
    }

    public static TheoryData<string, int, string, string> RentalCharges() => new()
    {
        // rule,                                          days, charge,     breakdown
        { "rental charge: 3 days are days",               3,    "540.00",   "3 × day" },
        { "rental charge: a tie goes to fewer units",     4,    "720.00",   "1 × week" },
        { "rental charge: a week beats 5 days",           5,    "720.00",   "1 × week" },
        { "rental charge: a week",                        7,    "720.00",   "1 × week" },
        { "rental charge: a week and 2 days",             9,    "1080.00",  "1 × week, 2 × day" },
        { "rental charge: two weeks tie with a week and 4 days", 11, "1440.00", "2 × week" },
        { "rental charge: a month ties with three weeks", 21,   "2160.00",  "1 × month" },
        { "rental charge: a month",                       28,   "2160.00",  "1 × month" },
        { "rental charge: a month and 2 days",            30,   "2520.00",  "1 × month, 2 × day" },
        { "rental charge: a month and a week",            35,   "2880.00",  "1 × month, 1 × week" },
        { "rental charge: a year",                        365,  "28260.00", "13 × month, 1 × day" },
    };

    [Theory]
    [MemberData(nameof(RentalCharges))]
    public void Rental_charge_is_the_cheapest_combination_of_days_weeks_and_months(string rule, int days, string charge, string breakdown)
    {
        var units = PriceCalculator.CheapestUnits(days, Example);

        Assert.True(
            (decimal.Parse(charge, CultureInfo.InvariantCulture), breakdown) == (units.Sum(u => u.Amount), Describe(units)),
            $"{rule}: got {units.Sum(u => u.Amount)} as {Describe(units)}");
        Assert.True(units.Sum(u => u.Count * DaysOf(u.Unit)) >= days, rule);
    }

    [Fact]
    public void Rental_charge_on_a_tie_of_cost_and_units_takes_the_smaller_unit()
    {
        // One day or one month cost the same here; the day is what the customer would expect.
        var units = PriceCalculator.CheapestUnits(1, new ProductRateCard(null, 100m, 400m, 100m, 0m));

        Assert.Equal("1 × day", Describe(units));
    }

    [Fact]
    public void Totals_follow_the_design_example_with_a_discount_and_tax()
    {
        var quote = PriceCalculator.Calculate(new PricingInput(
            Pickup, After("9.01:00"), [new PricingLine(7, 2, Example)], DiscountPercent: 10m, TaxRate: 0.15m));

        var line = Assert.Single(quote.Lines);
        Assert.Equal((ChargeableTime.OfDays(9), "1 × week, 2 × day", 1080m), (line.Time, Describe(line.Units), line.RentalCharge));
        Assert.Equal((2160m, false, 216m, 1944m), (line.Gross, line.MinimumChargeApplied, line.Discount, line.Net));
        Assert.Equal((2160m, 216m, 1944m, 291.60m, 2235.60m), (quote.Gross, quote.Discount, quote.Subtotal, quote.Tax, quote.Total));
    }

    [Fact]
    public void Totals_2_a_line_from_the_customers_own_list_gets_no_discount()
    {
        var quote = PriceCalculator.Calculate(new PricingInput(
            Pickup,
            After("9.01:00"),
            [new PricingLine(7, 2, Example, Discounted: false), new PricingLine(8, 1, Example)],
            DiscountPercent: 10m,
            TaxRate: 0.15m));

        Assert.Equal((2160m, 0m, 2160m), (quote.Lines[0].Gross, quote.Lines[0].Discount, quote.Lines[0].Net));
        Assert.Equal((1080m, 108m, 972m), (quote.Lines[1].Gross, quote.Lines[1].Discount, quote.Lines[1].Net));
        Assert.Equal((3240m, 108m, 3132m, 469.80m, 3601.80m), (quote.Gross, quote.Discount, quote.Subtotal, quote.Tax, quote.Total));
    }

    [Fact]
    public void Totals_1_a_line_costs_at_least_its_minimum_charge_for_each_unit()
    {
        var rates = Example with { MinimumCharge = 250m };

        var quote = PriceCalculator.Calculate(new PricingInput(Pickup, After("08:00"), [new PricingLine(7, 2, rates)], 0m, 0m));

        var line = Assert.Single(quote.Lines);
        Assert.Equal((180m, true, 500m), (line.RentalCharge, line.MinimumChargeApplied, line.Gross));
    }

    [Fact]
    public void Totals_1_a_charge_equal_to_the_minimum_does_not_count_as_raised()
    {
        var quote = PriceCalculator.Calculate(
            new PricingInput(Pickup, After("08:00"), [new PricingLine(7, 3, Example with { MinimumCharge = 180m })], 0m, 0m));

        Assert.Equal((false, 540m), (quote.Lines[0].MinimumChargeApplied, quote.Lines[0].Gross));
    }

    [Fact]
    public void Totals_1_a_half_day_hire_uses_the_half_day_rate()
    {
        var rates = Example with { HalfDayRate = 110m };

        var quote = PriceCalculator.Calculate(new PricingInput(Pickup, After("04:30"), [new PricingLine(7, 3, rates)], 0m, 0m));

        var line = Assert.Single(quote.Lines);
        Assert.Equal((ChargeableTime.HalfDay, "1 × half day", 110m, 330m), (line.Time, Describe(line.Units), line.RentalCharge, line.Gross));
    }

    /// <summary>
    /// A half day never costs more than one chargeable day would (M9): only rates where a week,
    /// a month or 84 days at the long-term rate cost less than the half-day rate change it.
    /// </summary>
    [Theory]
    [InlineData("a day costs more", 2160, null, "1 × half day", "110.00", AppliedRate.Standard)]
    [InlineData("a month costs the same", 110, null, "1 × half day", "110.00", AppliedRate.Standard)]
    [InlineData("a month costs less", 100, null, "1 × month", "100.00", AppliedRate.Standard)]
    [InlineData("84 days at the long-term rate cost less", 2160, 30, "3 × long-term month", "90.00", AppliedRate.LongTerm)]
    public void Totals_1_a_half_day_never_costs_more_than_one_day_would(
        string rule, int month, int? longTerm, string breakdown, string charge, AppliedRate rate)
    {
        var rates = Example with { HalfDayRate = 110m, MonthRate = month, LongTermRate = longTerm };

        var line = PriceCalculator.Calculate(new PricingInput(Pickup, After("02:00"), [new PricingLine(7, 1, rates)], 0m, 0m)).Lines[0];

        Assert.True(
            (ChargeableTime.HalfDay, breakdown, D(charge), rate) == (line.Time, Describe(line.Units), line.RentalCharge, line.Rate),
            $"{rule}: got {Describe(line.Units)} at {line.RentalCharge}");
    }

    public static TheoryData<string, string, string, string, string> Roundings() => new()
    {
        // rule,                                             gross,    discount %, tax rate, discount
        { "totals 2: half a cent rounds up, not to even",   "180.20", "12.5",     "0",      "22.53" },
        { "totals 2: below half a cent rounds down",        "180.10", "12.5",     "0",      "22.51" },
        { "totals 2: no discount",                          "180.20", "0",        "0",      "0.00" },
        { "totals 2: hundredths of a percent",              "333.33", "33.33",    "0",      "111.10" },
    };

    [Theory]
    [MemberData(nameof(Roundings))]
    public void Totals_2_and_3_round_each_lines_discount_to_cents_half_away_from_zero(
        string rule, string gross, string discountPercent, string taxRate, string discount)
    {
        var rates = new ProductRateCard(null, D(gross), D(gross) * 4, D(gross) * 12, 0m);

        var line = PriceCalculator.Calculate(new PricingInput(Pickup, After("08:00"), [new PricingLine(7, 1, rates)], D(discountPercent), D(taxRate))).Lines[0];

        Assert.True((D(discount), D(gross) - D(discount)) == (line.Discount, line.Net), $"{rule}: got {line.Discount} and {line.Net}");
    }

    [Fact]
    public void Totals_4_round_the_tax_on_the_subtotal_half_away_from_zero()
    {
        // 100.30 × 15 % is 15.045: banker's rounding would give 15.04.
        var quote = PriceCalculator.Calculate(new PricingInput(
            Pickup, After("08:00"), [new PricingLine(7, 1, new ProductRateCard(null, 100.30m, 400m, 1200m, 0m))], 0m, 0.15m));

        Assert.Equal((100.30m, 15.05m, 115.35m), (quote.Subtotal, quote.Tax, quote.Total));
    }

    [Fact]
    public void Totals_4_add_up_the_lines_before_the_tax_is_rounded()
    {
        // Each line's tax alone would be 0.015, rounding to 0.02 twice; on the subtotal it is 0.03.
        var cheap = new ProductRateCard(null, 0.10m, 0.40m, 1.20m, 0m);

        var quote = PriceCalculator.Calculate(new PricingInput(
            Pickup, After("08:00"), [new PricingLine(1, 1, cheap), new PricingLine(2, 1, cheap)], 0m, 0.15m));

        Assert.Equal((0.20m, 0.03m, 0.23m), (quote.Subtotal, quote.Tax, quote.Total));
        Assert.Equal([1, 2], quote.Lines.Select(l => l.ProductId));
    }

    [Fact]
    public void Each_line_counts_its_own_chargeable_time()
    {
        // Four hours and a bit: a half day for the product with a half-day rate, a day for the other.
        var quote = PriceCalculator.Calculate(new PricingInput(
            Pickup,
            After("05:00"),
            [new PricingLine(1, 1, Example with { HalfDayRate = 100m }), new PricingLine(2, 1, Example)],
            0m,
            0m));

        Assert.Equal([ChargeableTime.HalfDay, ChargeableTime.OfDays(1)], quote.Lines.Select(l => l.Time));
        Assert.Equal(280m, quote.Subtotal);
    }

    [Fact]
    public void A_quote_without_lines_is_zero()
    {
        var quote = PriceCalculator.Calculate(new PricingInput(Pickup, After("08:00"), [], 10m, 0.15m));

        Assert.Equal((0m, 0m, 0m), (quote.Subtotal, quote.Tax, quote.Total));
    }

    public static TheoryData<string, PricingInput> Refused() => new()
    {
        { "a quantity of 0", new PricingInput(Pickup, After("08:00"), [new PricingLine(1, 0, Example)], 0m, 0m) },
        { "a discount over 100 %", new PricingInput(Pickup, After("08:00"), [new PricingLine(1, 1, Example)], 100.01m, 0m) },
        { "a negative discount", new PricingInput(Pickup, After("08:00"), [new PricingLine(1, 1, Example)], -1m, 0m) },
        { "a negative tax rate", new PricingInput(Pickup, After("08:00"), [new PricingLine(1, 1, Example)], 0m, -0.01m) },
        { "more than ten years", new PricingInput(Pickup, After("3661.01:00"), [new PricingLine(1, 1, Example)], 0m, 0m) },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void The_calculator_refuses_input_the_api_never_sends(string what, PricingInput input) =>
        Assert.True(Record.Exception(() => PriceCalculator.Calculate(input)) is ArgumentOutOfRangeException, what);

    internal static string Describe(IEnumerable<ChargeUnitCount> units) =>
        string.Join(", ", units.Select(u => $"{u.Count} × {Name(u.Unit)}"));

    private static string Name(ChargeUnit unit) => unit switch
    {
        ChargeUnit.HalfDay => "half day",
        ChargeUnit.LongTermMonth => "long-term month",
        _ => unit.ToString().ToLowerInvariant(),
    };

    internal static int DaysOf(ChargeUnit unit) => unit switch
    {
        ChargeUnit.Month => PriceCalculator.DaysPerMonth,
        ChargeUnit.Week => PriceCalculator.DaysPerWeek,
        ChargeUnit.Day => 1,
        ChargeUnit.Weekend => PriceCalculator.DaysPerWeekend,
        ChargeUnit.LongTermMonth => PriceCalculator.DaysPerMonth,
        _ => 0,
    };

    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
}

using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.UnitTests.Pricing;

/// <summary>
/// The design's property tests: over random rates, weekend and long-term rates among them (M9),
/// pickups at any time of any day of the week, periods, quantities, discounts and tax rates, a
/// longer hire never costs less, the charge never exceeds days × DayRate, a weekend or long-term
/// rate never makes a hire cost more, no amount is negative, and the discount comes after the
/// rental charge and before the tax, and never on a line from a customer's own list. Each property
/// runs 1,000 cases.
/// </summary>
public sealed class PriceCalculatorPropertyTests
{
    /// <summary>A Monday: pickups fall from here to the Sunday after, so every day of the week comes up.</summary>
    private static readonly DateTime Monday = new(2027, 3, 1, 0, 0, 0);

    private const int MinutesPerWeek = 7 * 24 * 60;
    private const int MaxMinutes = 365 * 24 * 60;

    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);

    /// <summary>
    /// Rates in whole cents, as the price list stores them: a half day is at most a day, a weekend
    /// at least a day, and a long-term month above 0 and at most a month. About a third of the
    /// cards have no weekend rate and a third no long-term rate.
    /// </summary>
    private static readonly Gen<ProductRateCard> RateCards =
        from day in Gen.Choose(1, 1_000_000)
        from week in Gen.Choose(1, 5_000_000)
        from month in Gen.Choose(1, 20_000_000)
        from halfDayShare in Gen.Choose(0, 100)
        from minimum in Gen.Choose(0, 2_000_000)
        from weekendShare in Gen.Choose(-150, 300)
        from longTermShare in Gen.Choose(-50, 100)
        select new ProductRateCard(
            halfDayShare == 0 ? null : Math.Max(1, day * halfDayShare / 100) / 100m,
            day / 100m,
            week / 100m,
            month / 100m,
            minimum / 100m,
            weekendShare < 0 ? null : (day + ((long)day * weekendShare / 100)) / 100m,
            longTermShare <= 0 ? null : Math.Max(1, (long)month * longTermShare / 100) / 100m);

    private sealed record Case(
        ProductRateCard Rates, int Quantity, DateTime Pickup, int Minutes, decimal DiscountPercent, decimal TaxRate, bool Discounted)
    {
        public PricingInput Input(int minutes, ProductRateCard rates) => new(
            Pickup, Pickup.AddMinutes(minutes), [new PricingLine(1, Quantity, rates, Discounted: Discounted)], DiscountPercent, TaxRate);

        public PricingInput Input(int minutes) => Input(minutes, Rates);

        public PricingInput Input() => Input(Minutes);
    }

    /// <summary>
    /// Hires from a pickup at any minute of the week. Half of them are at most four days, so they
    /// often fall in a weekend window, and the rest up to a year, past the long-term rate's 84 days.
    /// </summary>
    private static readonly Gen<Case> Cases =
        from rates in RateCards
        from quantity in Gen.Choose(1, 20)
        from pickup in Gen.Choose(0, MinutesPerWeek - 1)
        from shortHire in Gen.Elements(true, false)
        from minutes in Gen.Choose(1, shortHire ? 4 * 24 * 60 : MaxMinutes)
        from discount in Gen.Choose(0, 5000)
        from tax in Gen.Choose(0, 9999)
        from discounted in Gen.Elements(true, true, false)
        select new Case(rates, quantity, Monday.AddMinutes(pickup), minutes, discount / 100m, tax / 10000m, discounted);

    [Fact]
    public void A_longer_hire_never_costs_less()
    {
        var pairs =
            from c in Cases
            from extra in Gen.OneOf(Gen.Choose(0, 3 * 24 * 60), Gen.Choose(0, MaxMinutes))
            select (c, longer: Math.Min(MaxMinutes, c.Minutes + extra));

        Check.One(Runs, Prop.ForAll(pairs.ToArbitrary(), pair =>
        {
            var shorter = PriceCalculator.Calculate(pair.c.Input());
            var longer = PriceCalculator.Calculate(pair.c.Input(pair.longer));
            return longer.Lines[0].Gross >= shorter.Lines[0].Gross
                && longer.Subtotal >= shorter.Subtotal
                && longer.Total >= shorter.Total;
        }));
    }

    /// <summary>A half day costs at most its rate, and a day or more at most the days × DayRate.</summary>
    [Fact]
    public void The_rental_charge_never_exceeds_the_days_times_the_day_rate()
    {
        Check.One(Runs, Prop.ForAll(Cases.ToArbitrary(), c =>
        {
            var line = PriceCalculator.Calculate(c.Input()).Lines[0];
            return line.Time.IsHalfDay
                ? line.RentalCharge <= c.Rates.HalfDayRate && c.Rates.HalfDayRate <= c.Rates.DayRate
                : line.RentalCharge <= line.Time.Days * c.Rates.DayRate;
        }));
    }

    [Fact]
    public void A_weekend_or_long_term_rate_never_makes_a_hire_cost_more_than_without_it()
    {
        Check.One(Runs, Prop.ForAll(Cases.ToArbitrary(), c =>
        {
            var line = PriceCalculator.Calculate(c.Input()).Lines[0];
            var withoutWeekend = PriceCalculator.Calculate(c.Input(c.Minutes, c.Rates with { WeekendRate = null })).Lines[0];
            var withoutLongTerm = PriceCalculator.Calculate(c.Input(c.Minutes, c.Rates with { LongTermRate = null })).Lines[0];
            var plain = PriceCalculator.Calculate(c.Input(c.Minutes, c.Rates with { WeekendRate = null, LongTermRate = null })).Lines[0];
            return line.RentalCharge <= withoutWeekend.RentalCharge
                && line.RentalCharge <= withoutLongTerm.RentalCharge
                && line.RentalCharge <= plain.RentalCharge
                && (line.Rate == AppliedRate.Standard) == (line.RentalCharge == plain.RentalCharge);
        }));
    }

    [Fact]
    public void No_amount_is_negative()
    {
        Check.One(Runs, Prop.ForAll(Cases.ToArbitrary(), c =>
        {
            var quote = PriceCalculator.Calculate(c.Input());
            var line = quote.Lines[0];
            decimal[] amounts = [line.RentalCharge, line.Gross, line.Discount, line.Net, quote.Gross, quote.Discount, quote.Subtotal, quote.Tax, quote.Total];
            return amounts.All(a => a >= 0) && line.Units.All(u => u.Count > 0 && u.Rate > 0);
        }));
    }

    [Fact]
    public void The_discount_comes_after_the_rental_charge_and_before_the_tax_and_never_on_a_line_from_a_customers_list()
    {
        Check.One(Runs, Prop.ForAll(Cases.ToArbitrary(), c =>
        {
            var quote = PriceCalculator.Calculate(c.Input());
            var line = quote.Lines[0];
            var discount = c.Discounted ? decimal.Round(line.Gross * c.DiscountPercent / 100, 2, MidpointRounding.AwayFromZero) : 0m;
            return line.Discount == discount
                && line.Net == line.Gross - discount
                && quote.Tax == decimal.Round(quote.Subtotal * c.TaxRate, 2, MidpointRounding.AwayFromZero);
        }));
    }

    [Fact]
    public void The_totals_add_up_and_the_breakdown_covers_the_chargeable_days()
    {
        Check.One(Runs, Prop.ForAll(Cases.ToArbitrary(), c =>
        {
            var quote = PriceCalculator.Calculate(c.Input());
            var line = quote.Lines[0];
            var coveredDays = line.Units.Sum(u => u.Count * PriceCalculatorTests.DaysOf(u.Unit));
            return line.RentalCharge == line.Units.Sum(u => u.Amount)
                && line.Gross == Math.Max(line.RentalCharge * c.Quantity, c.Rates.MinimumCharge * c.Quantity)
                && line.Discount <= line.Gross
                && line.Net == line.Gross - line.Discount
                && quote.Subtotal == line.Net
                && quote.Total == quote.Subtotal + quote.Tax
                && decimal.Round(quote.Tax, 2) == quote.Tax
                && (line.Time.IsHalfDay || coveredDays >= line.Time.Days)
                && line.Rate == PriceCalculator.RateOf(line.Units.Select(u => u.Unit));
        }));
    }
}

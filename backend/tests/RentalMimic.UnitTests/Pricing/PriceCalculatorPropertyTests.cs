using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.UnitTests.Pricing;

/// <summary>
/// The design's property tests: over random rates, periods, quantities, discounts and tax rates,
/// a longer hire never costs less, the charge never exceeds days × DayRate, and no amount is
/// negative. Each property runs 1,000 cases.
/// </summary>
public sealed class PriceCalculatorPropertyTests
{
    private static readonly DateTime Pickup = new(2027, 3, 1, 8, 0, 0);
    private const int MaxMinutes = 365 * 24 * 60;

    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);

    /// <summary>Rates in whole cents, as the price list stores them; a half day is at most a day.</summary>
    private static readonly Gen<ProductRateCard> RateCards =
        from day in Gen.Choose(1, 1_000_000)
        from week in Gen.Choose(1, 5_000_000)
        from month in Gen.Choose(1, 20_000_000)
        from halfDayShare in Gen.Choose(0, 100)
        from minimum in Gen.Choose(0, 2_000_000)
        select new ProductRateCard(
            halfDayShare == 0 ? null : Math.Max(1, day * halfDayShare / 100) / 100m,
            day / 100m,
            week / 100m,
            month / 100m,
            minimum / 100m);

    private sealed record Case(ProductRateCard Rates, int Quantity, int Minutes, decimal DiscountPercent, decimal TaxRate)
    {
        public PricingInput Input(int minutes) => new(
            Pickup, Pickup.AddMinutes(minutes), [new PricingLine(1, Quantity, Rates)], DiscountPercent, TaxRate);

        public PricingInput Input() => Input(Minutes);
    }

    private static readonly Gen<Case> Cases =
        from rates in RateCards
        from quantity in Gen.Choose(1, 20)
        from minutes in Gen.Choose(1, MaxMinutes)
        from discount in Gen.Choose(0, 5000)
        from tax in Gen.Choose(0, 9999)
        select new Case(rates, quantity, minutes, discount / 100m, tax / 10000m);

    [Fact]
    public void A_longer_hire_never_costs_less()
    {
        var pairs =
            from c in Cases
            from extra in Gen.Choose(0, MaxMinutes)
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

    [Fact]
    public void The_rental_charge_never_exceeds_the_days_times_the_day_rate()
    {
        Check.One(Runs, Prop.ForAll(Cases.ToArbitrary(), c =>
        {
            var line = PriceCalculator.Calculate(c.Input()).Lines[0];
            return line.Time.IsHalfDay
                ? line.RentalCharge == c.Rates.HalfDayRate && c.Rates.HalfDayRate <= c.Rates.DayRate
                : line.RentalCharge <= line.Time.Days * c.Rates.DayRate;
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
                && (line.Time.IsHalfDay || coveredDays >= line.Time.Days);
        }));
    }
}

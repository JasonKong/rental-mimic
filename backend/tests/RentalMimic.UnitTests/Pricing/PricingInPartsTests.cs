using System.Globalization;
using RentalMimic.Api.Modules.Pricing;
using static RentalMimic.UnitTests.Pricing.PriceCalculatorTests;

namespace RentalMimic.UnitTests.Pricing;

/// <summary>
/// Pricing a line whose units come back at different times, from the design's M8 section
/// (partial returns): one part per period, the minimum charge per unit, the discount on the sum.
/// </summary>
public sealed class PricingInPartsTests
{
    private static readonly DateTime Pickup = new(2027, 3, 1, 8, 0, 0);

    private static readonly ProductRateCard Example = new(null, 180m, 720m, 2160m, 0m);

    private static DateTime After(string duration) => Pickup + TimeSpan.Parse(duration, CultureInfo.InvariantCulture);

    private static PricingInput Input(ProductRateCard rates, int quantity, PricingPart[]? parts, string returnAfter = "2.09:00", decimal discount = 0m) =>
        new(Pickup, After(returnAfter), [new PricingLine(7, quantity, rates, parts)], discount, 0.15m);

    [Theory]
    [InlineData(1, "08:00")]
    [InlineData(3, "2.09:00")]
    [InlineData(2, "9.01:00")]
    public void A_line_in_one_part_prices_as_it_does_without_parts(int quantity, string returnAfter)
    {
        var whole = PriceCalculator.Calculate(Input(Example with { MinimumCharge = 200m }, quantity, null, returnAfter, 10m));
        var inOne = PriceCalculator.Calculate(
            Input(Example with { MinimumCharge = 200m }, quantity, [new PricingPart(quantity, After(returnAfter))], returnAfter, 10m));

        var (a, b) = (whole.Lines.Single(), inOne.Lines.Single());
        Assert.Equal((a.Time, a.RentalCharge, a.MinimumChargeApplied, a.Gross, a.Discount, a.Net), (b.Time, b.RentalCharge, b.MinimumChargeApplied, b.Gross, b.Discount, b.Net));
        Assert.Equal(Describe(a.Units), Describe(b.Units));
        Assert.Equal((whole.Subtotal, whole.Tax, whole.Total), (inOne.Subtotal, inOne.Tax, inOne.Total));
        var part = Assert.Single(b.Parts);
        Assert.Equal((quantity, a.Gross), (part.Quantity, part.Gross));
    }

    [Fact]
    public void Each_unit_is_priced_from_the_pickup_to_its_own_return()
    {
        // One back after 28 hours, two days; the other after 57 hours, three.
        var quote = PriceCalculator.Calculate(Input(Example, 2, [new PricingPart(1, After("1.04:00")), new PricingPart(1, After("2.09:00"))]));

        var line = quote.Lines.Single();
        Assert.Equal([ChargeableTime.OfDays(2), ChargeableTime.OfDays(3)], line.Parts.Select(p => p.Time));
        Assert.Equal([360m, 540m], line.Parts.Select(p => p.Gross));
        Assert.Equal((900m, 900m, 135m, 1035m), (line.Gross, quote.Subtotal, quote.Tax, quote.Total));
    }

    [Fact]
    public void The_part_that_comes_back_last_gives_the_line_its_time_and_working()
    {
        var line = PriceCalculator.Calculate(Input(Example, 3, [new PricingPart(1, After("2.09:00")), new PricingPart(2, After("05:00"))])).Lines.Single();

        Assert.Equal((ChargeableTime.OfDays(3), "3 × day", 540m), (line.Time, Describe(line.Units), line.RentalCharge));
        Assert.Equal([1, 2], line.Parts.Select(p => p.Quantity));
        Assert.Equal([After("2.09:00"), After("05:00")], line.Parts.Select(p => p.ReturnLocal));
        Assert.Equal(540m + 360m, line.Gross);
    }

    [Fact]
    public void The_minimum_charge_applies_to_each_unit_of_each_part()
    {
        var rates = Example with { MinimumCharge = 250m };

        var line = PriceCalculator.Calculate(Input(rates, 3, [new PricingPart(2, After("08:00")), new PricingPart(1, After("1.04:00"))])).Lines.Single();

        Assert.Equal([(true, 500m), (false, 360m)], line.Parts.Select(p => (p.MinimumChargeApplied, p.Gross)));
        Assert.Equal((true, 860m), (line.MinimumChargeApplied, line.Gross));
    }

    [Fact]
    public void The_discount_is_on_the_lines_gross_not_on_each_part()
    {
        // 12.5 % of 180.20 is 22.525, so a discount per part would round to 22.53 twice; on the
        // sum, 360.40, it is 45.05.
        var rates = new ProductRateCard(null, 180.20m, 720.80m, 2162.40m, 0m);

        var line = PriceCalculator.Calculate(
            Input(rates, 2, [new PricingPart(1, After("08:00")), new PricingPart(1, After("10:00"))], discount: 12.5m)).Lines.Single();

        Assert.Equal((360.40m, 45.05m, 315.35m), (line.Gross, line.Discount, line.Net));
    }

    public static TheoryData<string, PricingPart[]> BadParts() => new()
    {
        { "no parts", [] },
        { "fewer units than the line", [new PricingPart(1, After("08:00"))] },
        { "more units than the line", [new PricingPart(2, After("08:00")), new PricingPart(1, After("09:00"))] },
        { "a part without units", [new PricingPart(2, After("08:00")), new PricingPart(0, After("09:00"))] },
    };

    [Theory]
    [MemberData(nameof(BadParts))]
    public void Parts_add_up_to_the_lines_quantity(string what, PricingPart[] parts) =>
        Assert.True(Record.Exception(() => PriceCalculator.Calculate(Input(Example, 2, parts))) is ArgumentException, what);

    [Fact]
    public void A_part_comes_back_after_the_pickup() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => PriceCalculator.Calculate(Input(Example, 2, [new PricingPart(1, After("08:00")), new PricingPart(1, Pickup)])));
}

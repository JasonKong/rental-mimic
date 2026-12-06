using FluentValidation;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Seed;

namespace RentalMimic.UnitTests.Seed;

/// <summary>The customer and price list seed passes the same rules as data entered through the API.</summary>
public sealed class PricingSeedDataTests
{
    private static readonly IReadOnlyList<PricingSeedData.CustomerSeed> Customers = PricingSeedData.Customers;
    private static readonly IReadOnlyList<PricingSeedData.PriceListSeed> Lists = PricingSeedData.PriceLists;

    [Fact]
    public void Customers_pass_the_customer_rules_with_unique_names()
    {
        var validator = new CreateCustomerRequestValidator();
        Assert.All(Customers, c => AssertValid(validator, new CreateCustomerRequest(c.Name, c.Type, c.Email, c.Phone, c.DiscountPercent)));

        Assert.Equal((24, 24), (Customers.Count(c => c.Type == CustomerType.WalkIn), Customers.Count(c => c.Type == CustomerType.Account)));
        Assert.Equal(Customers.Count, Customers.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.InRange(Customers.Count(c => c.DiscountPercent > 0), 8, 20);
        Assert.Equal(2, Customers.Count(c => !c.IsActive));
        Assert.All(Customers.Where(c => c.Email is not null), c =>
            Assert.True(c.Email!.EndsWith(".example", StringComparison.Ordinal) || c.Email.EndsWith("@example.com", StringComparison.Ordinal), c.Email));
    }

    [Fact]
    public void Price_lists_are_one_per_region_and_date_in_their_regions_currency()
    {
        var validator = new CreatePriceListRequestValidator();
        var regions = SeedData.Regions.ToDictionary(r => r.Code);
        Assert.All(Lists, l => AssertValid(validator, new CreatePriceListRequest(l.Name, l.Currency, l.ValidFrom, l.RegionCode is null ? null : 1)));
        Assert.All(Lists.Where(l => l.RegionCode is not null), l => Assert.Equal(regions[l.RegionCode!].Currency, l.Currency));
        Assert.Equal(Lists.Count, Lists.Select(l => (l.RegionCode, l.ValidFrom)).Distinct().Count());
        Assert.Equal(
            [(null, new DateOnly(2026, 1, 1)), ("AUS", new DateOnly(2026, 1, 1)), ("NTH", new DateOnly(2026, 1, 1)), ("NTH", new DateOnly(2027, 7, 1))],
            Lists.Select(l => (l.RegionCode, l.ValidFrom)));
    }

    [Fact]
    public void Every_rate_passes_the_rate_rules_and_every_active_product_has_one_in_every_list()
    {
        var validator = new UpdatePriceRatesRequestValidator();
        var activeSkus = CatalogueSeedData.Products.Where(p => p.IsActive).Select(p => p.Sku).ToList();
        foreach (var list in Lists)
        {
            var inputs = list.Rates.Select((r, i) => new PriceRateInput(
                i + 1,
                Amounts.Format(r.Rates.DayRate),
                Amounts.Format(r.Rates.WeekRate),
                Amounts.Format(r.Rates.MonthRate),
                Amounts.Format(r.Rates.MinimumCharge),
                r.Rates.HalfDayRate is { } halfDay ? Amounts.Format(halfDay) : null)).ToList();
            AssertValid(validator, new UpdatePriceRatesRequest(inputs));
            Assert.All(list.Rates, r => Assert.True(
                new[] { r.Rates.DayRate, r.Rates.WeekRate, r.Rates.MonthRate, r.Rates.MinimumCharge, r.Rates.HalfDayRate ?? 0 }
                    .All(a => decimal.Round(a, 2) == a),
                $"{list.Name} {r.Sku} is not in whole cents"));
            Assert.Equal(list.Rates.Count, list.Rates.Select(r => r.Sku).Distinct(StringComparer.Ordinal).Count());
            Assert.Empty(activeSkus.Except(list.Rates.Select(r => r.Sku)));
        }

        Assert.Equal(60, Lists[0].Rates.Count);
        Assert.Equal(58, Lists[3].Rates.Count);
    }

    [Fact]
    public void Rates_follow_from_the_product_and_regions_scale_the_default_list()
    {
        var byList = Lists.ToDictionary(l => l.Name, l => l.Rates.ToDictionary(r => r.Sku, r => r.Rates));

        // The smallest mini excavator is its subcategory's base; the smallest pump has a half day and a minimum charge.
        Assert.Equal(new ProductRateCard(null, 160m, 640m, 1920m, 0m), byList["Default 2026"]["EXC-17"]);
        Assert.Equal(new ProductRateCard(30m, 50m, 200m, 600m, 40m), byList["Default 2026"]["PMS-5"]);
        Assert.Equal(new ProductRateCard(null, 168m, 672m, 2016m, 0m), byList["North 2026"]["EXC-17"]);
        Assert.Equal(new ProductRateCard(null, 173.04m, 692.16m, 2076.48m, 0m), byList["North from July 2027"]["EXC-17"]);
        Assert.Equal(152m, byList["Australia 2026"]["EXC-17"].DayRate);
        Assert.False(byList["North from July 2027"].ContainsKey("SLE-58"));
    }

    [Fact]
    public void Generating_again_gives_the_same_customers_and_lists()
    {
        Assert.Equal(Customers, PricingSeedData.GenerateCustomers());
        Assert.Equal(
            Lists.Select(l => (l.Name, l.RegionCode, l.Currency, l.ValidFrom, string.Join(';', l.Rates))),
            PricingSeedData.GeneratePriceLists().Select(l => (l.Name, l.RegionCode, l.Currency, l.ValidFrom, string.Join(';', l.Rates))));
    }

    private static void AssertValid<T>(IValidator<T> validator, T value)
    {
        var result = validator.Validate(value);
        Assert.True(result.IsValid, $"{value}: {string.Join(" ", result.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"))}");
    }
}

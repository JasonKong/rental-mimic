using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>Price lists written straight to the database.</summary>
public static class PricingTestData
{
    public static async Task<PriceList> CreatePriceListAsync(
        this ApiFactory api, string name, Region? region, DateOnly validFrom, Currency currency = Currency.NZD, params PriceRate[] rates)
    {
        var list = new PriceList
        {
            Name = name,
            RegionId = region?.Id,
            Currency = region?.Currency ?? currency,
            ValidFrom = validFrom,
        };
        list.Rates.AddRange(rates);
        await api.SaveAsync(list);
        return list;
    }

    /// <summary>One customer's own list (M9), in <paramref name="currency"/>.</summary>
    public static async Task<PriceList> CreateCustomerPriceListAsync(
        this ApiFactory api, string name, Customer customer, DateOnly validFrom, Currency currency = Currency.NZD, params PriceRate[] rates)
    {
        var list = new PriceList { Name = name, CustomerId = customer.Id, Currency = currency, ValidFrom = validFrom };
        list.Rates.AddRange(rates);
        await api.SaveAsync(list);
        return list;
    }

    /// <summary>Rates for a product: a week costs four days and a month twelve.</summary>
    public static PriceRate Rate(Product product, decimal day, decimal? halfDay = null, decimal minimum = 0, decimal? weekend = null, decimal? longTerm = null) => new()
    {
        ProductId = product.Id,
        HalfDayRate = halfDay,
        DayRate = day,
        WeekRate = day * 4,
        MonthRate = day * 12,
        MinimumCharge = minimum,
        WeekendRate = weekend,
        LongTermRate = longTerm,
    };
}

using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.PricingTestData;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Pricing;

/// <summary>
/// A customer's own price lists (M9): starting and versioning them through the API, and which
/// list prices each line of a quote.
/// </summary>
public sealed class CustomerPriceListTests(ApiFactory api) : ApiTest(api)
{
    private static readonly DateOnly January = new(2027, 1, 1);
    private static readonly DateOnly March = new(2027, 3, 1);

    /// <summary>Two account customers: Harbour Builders with 10 % off and Alpine Civil with 5 %.</summary>
    private sealed record Stock(World World, Product Mini, Product Loader, Customer Harbour, Customer Alpine);

    private async Task<Stock> StockAsync()
    {
        var world = await Api.CreateWorldAsync();
        var excavators = await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving"));
        return new Stock(
            world,
            await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator"),
            await Api.CreateProductAsync(excavators, "LDR-10", "Skid steer loader"),
            await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 10),
            await Api.CreateAccountAsync("Alpine Civil", "accounts@alpine.example", 5));
    }

    private static object NewList(int? customerId, string currency = "NZD", string validFrom = "2027-03-01", string name = "Harbour 2027", int? regionId = null) =>
        new { name, currency, validFrom, customerId, regionId };

    /// <summary>One unit of each product for a day, from Tuesday 2 March 08:00 by default.</summary>
    private static object Quote(Branch branch, int? customerId, string pickupAt = "2027-03-02T08:00", params Product[] products) => new
    {
        branchId = branch.Id,
        customerId,
        pickupAt,
        returnAt = (DateTime.Parse(pickupAt, System.Globalization.CultureInfo.InvariantCulture) + TimeSpan.FromDays(1))
            .ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture),
        lines = products.Select(p => new { productId = p.Id, quantity = 1 }).ToArray(),
    };

    private async Task<HttpResponseMessage> PostQuoteAsync(object body)
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        return await client.SendJsonAsync(HttpMethod.Post, "/api/pricing/quote", body);
    }

    private async Task<QuoteResponse> QuoteAsync(object body) => await (await PostQuoteAsync(body)).ReadOkJsonAsync<QuoteResponse>();

    private static async Task<string> ErrorAsync(HttpResponseMessage response, string field)
    {
        await AssertFieldError(response, field);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString()!;
    }

    private static QuotePriceList Named(PriceList list) => new(list.Id, list.Name, list.RegionId, list.ValidFrom, list.CustomerId);

    private static Money Nzd(string amount) => new(amount, Currency.NZD);

    [Fact]
    public async Task An_admin_starts_a_list_for_an_account_customer_in_either_currency()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var nzd = await (await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.Harbour.Id, name: "  Harbour 2027 ")))
            .ReadOkJsonAsync<PriceListResponse>(HttpStatusCode.Created);
        var aud = await (await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.Harbour.Id, "AUD", name: "Harbour AUD")))
            .ReadOkJsonAsync<PriceListResponse>(HttpStatusCode.Created);

        Assert.Equal(
            ("Harbour 2027", (int?)null, (string?)null, (int?)s.Harbour.Id, "Harbour Builders", Currency.NZD, March),
            (nzd.Name, nzd.RegionId, nzd.RegionName, nzd.CustomerId, nzd.CustomerName, nzd.Currency, nzd.ValidFrom));
        Assert.Equal(["EXC-17", "LDR-10"], nzd.Rows.Select(r => r.Sku));
        Assert.All(nzd.Rows, r => Assert.Null(r.Rates));
        Assert.Equal((s.Harbour.Id, Currency.AUD), (aud.CustomerId, aud.Currency));
        var read = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/price-lists/{nzd.Id}")).ReadOkJsonAsync<PriceListResponse>();
        Assert.Equal((s.Harbour.Id, "Harbour Builders"), (read.CustomerId, read.CustomerName));
    }

    [Fact]
    public async Task A_customer_list_is_for_one_active_account_customer_and_never_also_for_a_region()
    {
        var s = await StockAsync();
        var walkIn = await Api.CreateWalkInAsync("Ana Lee");
        var inactive = await Api.CreateAccountAsync("Closed Ltd", "accounts@closed.example", isActive: false);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        async Task<string> RefusedAsync(object body) =>
            await ErrorAsync(await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", body), "customerId");

        Assert.Equal("Only an account customer has its own price list.", await RefusedAsync(NewList(walkIn.Id)));
        Assert.Equal("This customer is inactive.", await RefusedAsync(NewList(inactive.Id)));
        Assert.Equal("Choose a customer.", await RefusedAsync(NewList(s.Alpine.Id + 100)));
        Assert.Equal("Choose a customer.", await RefusedAsync(NewList(0)));
        Assert.Equal("A list is for a region or a customer, not both.", await RefusedAsync(NewList(s.Harbour.Id, regionId: s.World.North.Id)));
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<PriceList>().CountAsync(Ct)));
    }

    [Fact]
    public async Task Each_customer_has_one_list_per_currency_and_start_date()
    {
        var s = await StockAsync();
        await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var taken = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.Harbour.Id));
        var otherCurrency = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.Harbour.Id, "AUD"));
        var otherCustomer = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.Alpine.Id));
        var regional = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(null, regionId: s.World.North.Id));
        var defaults = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(null));

        Assert.Equal("Another NZD list for this customer starts on this date.", await ErrorAsync(taken, "validFrom"));
        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Created],
            new[] { otherCurrency, otherCustomer, regional, defaults }.Select(r => r.StatusCode));
    }

    [Fact]
    public async Task A_customer_lists_versions_keep_its_customer_currency_and_rates_and_their_own_dates()
    {
        var s = await StockAsync();
        var list = await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, March, rates: [Rate(s.Mini, 160, weekend: 320)]);
        await Api.CreateCustomerPriceListAsync("Harbour AUD 2028", s.Harbour, new DateOnly(2028, 1, 1), Currency.AUD);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var copy = await (await client.SendJsonAsync(
                HttpMethod.Post, $"/api/price-lists/{list.Id}/copy", new { name = "Harbour 2028", validFrom = "2028-01-01" }))
            .ReadOkJsonAsync<PriceListResponse>(HttpStatusCode.Created);
        var again = await client.SendJsonAsync(HttpMethod.Post, $"/api/price-lists/{list.Id}/copy", new { name = "Again", validFrom = "2028-01-01" });
        var moved = await client.SendJsonAsync(
            HttpMethod.Put, $"/api/price-lists/{copy.Id}", new { name = "Harbour 2028", validFrom = "2027-03-01" }, $"\"{copy.Version}\"");

        Assert.Equal(
            ((int?)null, (int?)s.Harbour.Id, "Harbour Builders", Currency.NZD, new DateOnly(2028, 1, 1)),
            (copy.RegionId, copy.CustomerId, copy.CustomerName, copy.Currency, copy.ValidFrom));
        Assert.Equal(new ProductRates(null, "160.00", "640.00", "1920.00", "0.00", "320.00", null), copy.Rows.Single(r => r.Sku == "EXC-17").Rates);
        await AssertFieldError(again, "validFrom");
        await AssertFieldError(moved, "validFrom");
    }

    [Fact]
    public async Task Customer_lists_come_after_the_regional_ones_by_customer_name_and_can_be_listed_alone()
    {
        var s = await StockAsync();
        var defaults = await Api.CreatePriceListAsync("Default", null, March);
        var north = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        var harbour = await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, March, rates: [Rate(s.Mini, 160)]);
        var harbourLater = await Api.CreateCustomerPriceListAsync("Harbour 2027 B", s.Harbour, March.AddMonths(6));
        var harbourAud = await Api.CreateCustomerPriceListAsync("Harbour AUD", s.Harbour, March, Currency.AUD);
        var alpine = await Api.CreateCustomerPriceListAsync("Alpine 2027", s.Alpine, March);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var all = await (await client.SendJsonAsync(HttpMethod.Get, "/api/price-lists")).ReadOkJsonAsync<List<PriceListSummary>>();
        var harbours = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/price-lists?customerId={s.Harbour.Id}"))
            .ReadOkJsonAsync<List<PriceListSummary>>();

        Assert.Equal([defaults.Id, north.Id, alpine.Id, harbourAud.Id, harbourLater.Id, harbour.Id], all.Select(l => l.Id));
        Assert.Equal([harbourAud.Id, harbourLater.Id, harbour.Id], harbours.Select(l => l.Id));
        Assert.Equal(
            new PriceListSummary(harbour.Id, "Harbour 2027", null, null, s.Harbour.Id, "Harbour Builders", Currency.NZD, March, 1),
            harbours[2]);
    }

    [Fact]
    public async Task A_line_is_priced_from_the_customers_own_list_without_the_discount_and_the_others_from_the_regions_list_with_it()
    {
        var s = await StockAsync();
        var north = await Api.CreatePriceListAsync("North 2027", s.World.North, January, rates: [Rate(s.Mini, 180), Rate(s.Loader, 150)]);
        var own = await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, January, rates: [Rate(s.Mini, 160)]);

        var quote = await QuoteAsync(Quote(s.World.Auckland, s.Harbour.Id, products: [s.Mini, s.Loader]));

        Assert.Equal(Named(north), quote.PriceList);
        Assert.Equal([Named(own), Named(north)], quote.Lines.Select(l => l.PriceList));
        Assert.Equal((Nzd("160.00"), Nzd("0.00"), Nzd("160.00")), (quote.Lines[0].Gross, quote.Lines[0].Discount, quote.Lines[0].Net));
        Assert.Equal((Nzd("150.00"), Nzd("15.00"), Nzd("135.00")), (quote.Lines[1].Gross, quote.Lines[1].Discount, quote.Lines[1].Net));
        Assert.Equal((Nzd("310.00"), Nzd("15.00"), Nzd("295.00"), Nzd("44.25"), Nzd("339.25")), (quote.Gross, quote.Discount, quote.Subtotal, quote.Tax, quote.Total));
        Assert.Equal(10m, quote.DiscountPercent);
    }

    [Fact]
    public async Task A_customer_list_adds_to_the_default_list_where_the_region_has_none()
    {
        var s = await StockAsync();
        var defaults = await Api.CreatePriceListAsync("Default", null, January, rates: [Rate(s.Mini, 200), Rate(s.Loader, 170)]);
        var own = await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, January, rates: [Rate(s.Mini, 160)]);

        var quote = await QuoteAsync(Quote(s.World.Auckland, s.Harbour.Id, products: [s.Mini, s.Loader]));

        Assert.Equal(Named(defaults), quote.PriceList);
        Assert.Equal([Named(own), Named(defaults)], quote.Lines.Select(l => l.PriceList));
        Assert.Equal([Nzd("160.00"), Nzd("153.00")], quote.Lines.Select(l => l.Net));
    }

    [Fact]
    public async Task Only_the_quotes_customer_gets_its_list()
    {
        var s = await StockAsync();
        var north = await Api.CreatePriceListAsync("North 2027", s.World.North, January, rates: [Rate(s.Mini, 180)]);
        await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, January, rates: [Rate(s.Mini, 160)]);

        var alpine = await QuoteAsync(Quote(s.World.Auckland, s.Alpine.Id, products: [s.Mini]));
        var nobody = await QuoteAsync(Quote(s.World.Auckland, null, products: [s.Mini]));

        Assert.Equal((Named(north), Nzd("180.00"), Nzd("9.00")), (alpine.Lines[0].PriceList, alpine.Lines[0].Gross, alpine.Lines[0].Discount));
        Assert.Equal((Named(north), Nzd("180.00")), (nobody.Lines[0].PriceList, nobody.Lines[0].Net));
    }

    [Fact]
    public async Task A_customer_list_applies_in_its_currency_only()
    {
        var s = await StockAsync();
        var north = await Api.CreatePriceListAsync("North 2027", s.World.North, January, rates: [Rate(s.Mini, 180)]);
        await Api.CreatePriceListAsync("Australia 2027", s.World.Australia, January, rates: [Rate(s.Mini, 170)]);
        var aud = await Api.CreateCustomerPriceListAsync("Harbour AUD", s.Harbour, January, Currency.AUD, rates: [Rate(s.Mini, 150)]);

        var auckland = await QuoteAsync(Quote(s.World.Auckland, s.Harbour.Id, products: [s.Mini]));
        var sydney = await QuoteAsync(Quote(s.World.Sydney, s.Harbour.Id, products: [s.Mini]));

        Assert.Equal((Named(north), "180.00"), (auckland.Lines[0].PriceList, auckland.Lines[0].Gross.Amount));
        Assert.Equal((Named(aud), new Money("150.00", Currency.AUD)), (sydney.Lines[0].PriceList, sydney.Lines[0].Gross));
    }

    [Theory]
    [InlineData("2027-03-04T08:00", "North 2027", "180.00", "150.00")]
    [InlineData("2027-03-05T08:00", "Harbour 2027", "160.00", "140.00")]
    [InlineData("2027-03-09T08:00", "Harbour 2027", "160.00", "140.00")]
    [InlineData("2027-03-10T08:00", "Harbour 2027 B", "155.00", "150.00")]
    public async Task A_customer_list_applies_from_its_start_and_its_newest_version_replaces_the_older_entirely(
        string pickupAt, string miniList, string mini, string loader)
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, January, rates: [Rate(s.Mini, 180), Rate(s.Loader, 150)]);
        await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, new DateOnly(2027, 3, 5), rates: [Rate(s.Mini, 160), Rate(s.Loader, 140)]);
        await Api.CreateCustomerPriceListAsync("Harbour 2027 B", s.Harbour, new DateOnly(2027, 3, 10), rates: [Rate(s.Mini, 155)]);

        var quote = await QuoteAsync(Quote(s.World.Auckland, s.Harbour.Id, pickupAt, s.Mini, s.Loader));

        Assert.Equal((miniList, mini, loader), (quote.Lines[0].PriceList.Name, quote.Lines[0].Gross.Amount, quote.Lines[1].Gross.Amount));
    }

    [Fact]
    public async Task A_product_only_the_customers_list_prices_is_priced_from_it_but_its_list_alone_is_no_price_list()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, January, rates: [Rate(s.Loader, 150)]);
        var own = await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, January, rates: [Rate(s.Mini, 160)]);
        await Api.CreateCustomerPriceListAsync("Harbour AUD", s.Harbour, January, Currency.AUD, rates: [Rate(s.Mini, 150)]);

        var harbour = await QuoteAsync(Quote(s.World.Auckland, s.Harbour.Id, products: [s.Mini]));
        var nobody = await PostQuoteAsync(Quote(s.World.Auckland, null, products: [s.Mini]));
        var sydney = await PostQuoteAsync(Quote(s.World.Sydney, s.Harbour.Id, products: [s.Mini]));

        Assert.Equal(Named(own), harbour.Lines[0].PriceList);
        await AssertProblem(nobody, HttpStatusCode.UnprocessableEntity, "NO_PRICE");
        await AssertProblem(sydney, HttpStatusCode.UnprocessableEntity, "NO_PRICE");
    }

    [Fact]
    public async Task The_database_refuses_a_list_for_a_region_and_a_customer_and_a_second_customer_list_on_one_date()
    {
        var s = await StockAsync();
        await Api.CreateCustomerPriceListAsync("Harbour 2027", s.Harbour, March);

        var both = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(
            new PriceList { Name = "Both", RegionId = s.World.North.Id, CustomerId = s.Harbour.Id, Currency = Currency.NZD, ValidFrom = January }));
        var twice = await Assert.ThrowsAsync<DbUpdateException>(() => Api.CreateCustomerPriceListAsync("Again", s.Harbour, March));

        Assert.Contains("CK_PriceLists_Owner", both.InnerException?.Message, StringComparison.Ordinal);
        Assert.Contains("IX_PriceLists_CustomerId_Currency_ValidFrom", twice.InnerException?.Message, StringComparison.Ordinal);
    }
}

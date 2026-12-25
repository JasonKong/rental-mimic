using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M18 "from" prices: the lowest list day rate of a product in each currency, from the
/// lists a quote would use today, never a customer's, and nothing when there is no rate.
/// </summary>
public sealed class PublicRateTests(ApiFactory api) : OrderTestBase(api)
{
    private static string Query(params string[] products) =>
        "/api/public/rates?" + string.Join('&', products.Select(p => $"product={p}"));

    private static Money Aud(string amount) => new(amount, Currency.AUD);

    [Fact]
    public async Task Each_currency_has_its_lowest_day_rate_and_the_branch_that_has_it()
    {
        // A second New Zealand region with a cheaper list; Hamilton in North is dearer.
        var south = await Api.CreateRegionAsync("STH", "South");
        var dunedin = await Api.CreateBranchAsync(south, "DUN01", "Dunedin");
        await Api.CreatePriceListAsync("South 2027", south, new DateOnly(2027, 1, 1), rates: [PricingTestData.Rate(Mini, 150)]);
        using var client = CreateClient();

        var answer = await GetAsync<List<PublicProductRates>>(client, Query(Mini.Slug, Loader.Slug));

        var mini = answer.Single(r => r.Product == Mini.Slug);
        Assert.Equal(
            [(Nzd("150.00"), dunedin.Slug), (Aud("170.00"), "sydney")],
            mini.Rates.Select(r => (r.DayRate, r.Branch.Slug)).OrderBy(r => r.DayRate.Currency));
        var loader = answer.Single(r => r.Product == Loader.Slug);
        Assert.Equal(
            [(Nzd("150.00"), "auckland"), (Aud("140.00"), "sydney")],
            loader.Rates.Select(r => (r.DayRate, r.Branch.Slug)).OrderBy(r => r.DayRate.Currency));
    }

    [Fact]
    public async Task The_list_in_force_today_is_used_not_a_later_version_and_not_a_customers_own()
    {
        await Api.CreatePriceListAsync("North mid-2027", World.North, new DateOnly(2027, 6, 1), rates: [PricingTestData.Rate(Mini, 100)]);
        await Api.CreateCustomerPriceListAsync("Harbour's own", Account, new DateOnly(2027, 1, 1), rates: [PricingTestData.Rate(Mini, 90)]);
        using var client = CreateClient();

        var answer = await GetAsync<List<PublicProductRates>>(client, Query(Mini.Slug));

        Assert.Equal(Nzd("180.00"), answer.Single().Rates.Single(r => r.DayRate.Currency == Currency.NZD).DayRate);
    }

    [Fact]
    public async Task A_signed_in_customer_with_their_own_list_gets_their_own_from_prices()
    {
        await Api.CreateCustomerPriceListAsync("Harbour's own", Account, new DateOnly(2027, 1, 1), rates: [PricingTestData.Rate(Mini, 90)]);
        await Api.CreateCustomerLoginAsync("buyer@harbour.example", Account.Id);
        using var buyer = await Api.SignedInShopClientAsync("buyer@harbour.example");
        using var visitor = CreateClient();

        var own = await GetAsync<List<PublicProductRates>>(buyer, $"/api/shop/rates?product={Mini.Slug}&product={Loader.Slug}");
        using var signedOut = await visitor.GetAsync($"/api/shop/rates?product={Mini.Slug}", Ct);

        // Their list is in New Zealand dollars only; the loader is not on it, so the base rate less their discount.
        Assert.Equal(Nzd("90.00"), Assert.Single(own.Single(r => r.Product == Mini.Slug).Rates).DayRate);
        var loader = Assert.Single(own.Single(r => r.Product == Loader.Slug).Rates).DayRate;
        var discounted = Math.Round(150m * (100 - Account.DiscountPercent) / 100, 2, MidpointRounding.AwayFromZero);
        Assert.Equal(Nzd(discounted.ToString("0.00", CultureInfo.InvariantCulture)), loader);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
    }

    [Fact]
    public async Task A_customer_without_their_own_list_gets_no_rates_of_their_own()
    {
        await Api.CreateCustomerLoginAsync("buyer@harbour.example", Account.Id);
        using var buyer = await Api.SignedInShopClientAsync("buyer@harbour.example");

        var own = await GetAsync<List<PublicProductRates>>(buyer, $"/api/shop/rates?product={Mini.Slug}");

        Assert.Empty(own.Single().Rates);
    }

    [Fact]
    public async Task A_new_version_shows_as_soon_as_it_starts()
    {
        await Api.CreatePriceListAsync("North today", World.North, new DateOnly(2027, 3, 1), rates: [PricingTestData.Rate(Mini, 120)]);
        using var client = CreateClient();

        var answer = await GetAsync<List<PublicProductRates>>(client, Query(Mini.Slug));

        Assert.Equal(Nzd("120.00"), answer.Single().Rates.Single(r => r.DayRate.Currency == Currency.NZD).DayRate);
    }

    [Fact]
    public async Task A_product_with_no_rate_is_listed_with_none_and_unknown_or_inactive_ones_are_left_out()
    {
        var breakers = await Api.CreateCategoryAsync("Breakers");
        var breaker = await Api.CreateProductAsync(breakers, "BRK-01", "Rock breaker");
        var retired = await Api.CreateProductAsync(breakers, "BRK-02", "Old breaker");
        await Api.QueryAsync(async db =>
        {
            await db.Set<Product>().Where(p => p.Id == retired.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false), Ct);
            return 0;
        });
        using var client = CreateClient();

        var answer = await GetAsync<List<PublicProductRates>>(client, Query(breaker.Slug, retired.Slug, "no-such-product"));

        var only = Assert.Single(answer);
        Assert.Equal((breaker.Slug, 0), (only.Product, only.Rates.Count));
    }

    [Fact]
    public async Task An_inactive_branch_does_not_set_the_price()
    {
        var south = await Api.CreateRegionAsync("STH", "South");
        await Api.CreateBranchAsync(south, "DUN01", "Dunedin", isActive: false);
        await Api.CreatePriceListAsync("South 2027", south, new DateOnly(2027, 1, 1), rates: [PricingTestData.Rate(Mini, 50)]);
        using var client = CreateClient();

        var answer = await GetAsync<List<PublicProductRates>>(client, Query(Mini.Slug));

        Assert.Equal(Nzd("180.00"), answer.Single().Rates.Single(r => r.DayRate.Currency == Currency.NZD).DayRate);
    }

    [Fact]
    public async Task More_than_fifty_products_is_a_field_error_and_the_answer_is_never_cached()
    {
        using var client = CreateClient();

        var many = await client.GetAsync(new Uri(Query([.. Enumerable.Range(0, 51).Select(i => $"p{i}")]), UriKind.Relative), Ct);
        var ok = await client.GetAsync(new Uri(Query(Mini.Slug), UriKind.Relative), Ct);

        await AssertFieldError(many, "product");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("no-store", ok.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task The_answer_carries_only_what_a_visitor_may_see()
    {
        using var client = CreateClient();

        var fields = await client.FieldsAsync(Query(Mini.Slug));

        Assert.Equal(
            ["[].product", "[].rates", "[].rates[].branch", "[].rates[].branch.name", "[].rates[].branch.slug", "[].rates[].dayRate",
             "[].rates[].dayRate.amount", "[].rates[].dayRate.currency"],
            fields.ToList());
    }
}

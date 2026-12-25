using System.Net;
using System.Text.Json;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M18 list form of the public availability: a band and a list price for each product
/// of a page, which must agree with M13's answer for one product at the same branch and period.
/// </summary>
public sealed class PublicProductAvailabilityTests(ApiFactory api) : OrderTestBase(api)
{
    private static string Query(string branch, string[] products, string from = Tomorrow8, string to = Thursday17) =>
        $"/api/public/availability/products?branch={branch}&from={from}&to={to}" + string.Concat(products.Select(p => $"&product={p}"));

    private static string One(string branch, string product, string from = Tomorrow8, string to = Thursday17) =>
        $"/api/public/availability?branch={branch}&product={product}&quantity=1&from={from}&to={to}";

    [Fact]
    public async Task Each_product_has_the_band_and_the_price_the_single_product_answer_gives()
    {
        // Auckland: two minis (one held below), a loader; no breaker rate; Sydney has one mini.
        var breakers = await Api.CreateCategoryAsync("Breakers");
        var breaker = await Api.CreateProductAsync(breakers, "BRK-01", "Rock breaker");
        await Api.CreateAssetAsync(breaker, World.Auckland, "BRK-0001");
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await (await staff.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Mini.Id, quantity = 1, startAt = Tomorrow8, endAt = Thursday17 }))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);
        using var client = CreateClient();

        foreach (var branch in new[] { "auckland", "sydney", "hamilton" })
        {
            var list = await GetAsync<List<PublicProductAvailability>>(client, Query(branch, [Mini.Slug, Loader.Slug, breaker.Slug]));

            foreach (var item in list)
            {
                var single = await GetAsync<PublicAvailability>(client, One(branch, item.Product));
                Assert.Equal((single.Band, single.Price), (item.Band, item.Price));
            }

            Assert.Equal([Mini.Slug, Loader.Slug, breaker.Slug], list.Select(i => i.Product));
        }
    }

    [Fact]
    public async Task The_bands_and_prices_are_the_expected_ones_and_a_product_with_no_rate_has_no_price()
    {
        var breakers = await Api.CreateCategoryAsync("Breakers");
        var breaker = await Api.CreateProductAsync(breakers, "BRK-01", "Rock breaker");
        await Api.CreateAssetAsync(breaker, World.Auckland, "BRK-0001");
        await Api.CreateAssetAsync(Mini, World.Auckland, "EXC-0003");
        using var client = CreateClient();

        var list = await GetAsync<List<PublicProductAvailability>>(client, Query("auckland", [Loader.Slug, Mini.Slug, breaker.Slug]));

        Assert.Equal(
            [
                (Loader.Slug, PublicAvailabilityBand.Few, true),
                (Mini.Slug, PublicAvailabilityBand.Available, true),
                (breaker.Slug, PublicAvailabilityBand.Few, false),
            ],
            list.Select(i => (i.Product, i.Band, i.Price is not null)));
    }

    [Fact]
    public async Task The_search_lists_only_products_with_a_unit_free_and_pages_after_filtering()
    {
        var breakers = await Api.CreateCategoryAsync("Breakers");
        var breaker = await Api.CreateProductAsync(breakers, "BRK-01", "Rock breaker");
        var drill = await Api.CreateProductAsync(breakers, "DRL-01", "Rock drill");
        await Api.CreateAssetAsync(drill, World.Auckland, "DRL-0001");
        using var client = CreateClient();
        var search = $"/api/public/availability/search?branch=auckland&from={Tomorrow8}&to={Thursday17}&pageSize=1";

        // The breaker has no unit in Auckland, so it takes no place on a page.
        var first = await GetAsync<PagedResult<PublicProductSummary>>(client, $"{search}&q=Rock");
        var beyond = await GetAsync<PagedResult<PublicProductSummary>>(client, $"{search}&q=Rock&page=2");
        var inCategory = await GetAsync<PagedResult<PublicProductSummary>>(client, $"{search}&category={breakers.Slug}");

        Assert.Equal((1, drill.Slug), (first.Total, Assert.Single(first.Items).Slug));
        Assert.Empty(beyond.Items);
        Assert.Equal(drill.Slug, Assert.Single(inCategory.Items).Slug);
        Assert.DoesNotContain(first.Items, item => item.Slug == breaker.Slug);
        using var unknown = await client.GetAsync($"/api/public/availability/search?branch=nowhere&from={Tomorrow8}&to={Thursday17}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Unknown_and_inactive_products_are_left_out_and_the_order_asked_is_kept()
    {
        var old = await Api.CreateProductAsync(await Api.CreateCategoryAsync("Old"), "OLD-01", "Retired", isActive: false);
        using var client = CreateClient();

        var list = await GetAsync<List<PublicProductAvailability>>(client, Query("auckland", [Mini.Slug, "no-such", old.Slug, Loader.Slug]));

        Assert.Equal([Mini.Slug, Loader.Slug], list.Select(i => i.Product));
    }

    [Theory]
    [InlineData("auckland", "2027-03-01T08:00", "2027-03-04T17:00", "from")]
    [InlineData("auckland", "2027-03-07T08:00", "2027-03-08T17:00", "from")]
    [InlineData("auckland", "2027-03-02T08:00:30", "2027-03-04T17:00", "from")]
    [InlineData("auckland", "2027-03-02T08:00", "2027-03-02T07:00", "to")]
    [InlineData("no-such-branch", "2027-03-02T08:00", "2027-03-04T17:00", "branch")]
    public async Task A_period_or_branch_that_breaks_the_rules_is_a_field_error_as_for_one_product(string branch, string from, string to, string field)
    {
        using var client = CreateClient();

        var response = await client.GetAsync(new Uri(Query(branch, [Mini.Slug], from, to), UriKind.Relative), Ct);

        await AssertFieldError(response, field);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task More_than_fifty_products_is_a_field_error_and_the_answer_is_never_cached()
    {
        using var client = CreateClient();

        var many = await client.GetAsync(new Uri(Query("auckland", [.. Enumerable.Range(0, 51).Select(i => $"p{i}")]), UriKind.Relative), Ct);
        var ok = await client.GetAsync(new Uri(Query("auckland", [Mini.Slug]), UriKind.Relative), Ct);

        await AssertFieldError(many, "product");
        Assert.All([many, ok], response => Assert.True(response.Headers.CacheControl?.NoStore));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task The_answer_carries_only_what_a_visitor_may_see()
    {
        using var client = CreateClient();

        var fields = await client.FieldsAsync(Query("auckland", [Mini.Slug]));

        Assert.Equal(
            ["[].band", "[].price", "[].price.chargeableDays", "[].price.currency", "[].price.isHalfDay", "[].price.subtotal", "[].price.subtotal.amount",
             "[].price.subtotal.currency", "[].price.tax", "[].price.tax.amount", "[].price.tax.currency", "[].price.taxRate", "[].price.total",
             "[].price.total.amount", "[].price.total.currency", "[].product"],
            fields.ToList());
    }
}

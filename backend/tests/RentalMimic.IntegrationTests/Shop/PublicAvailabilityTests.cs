using System.Net;
using System.Text.Json;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M13 availability and list prices for the public: a band and never a count, the
/// branch's list price without any customer's, an order's rules for the period, and no caching.
/// </summary>
public sealed class PublicAvailabilityTests(ApiFactory api) : OrderTestBase(api)
{
    private string Query(string branch = "auckland", string? product = null, int quantity = 1, string from = Tomorrow8, string to = Thursday17) =>
        $"/api/public/availability?branch={branch}&product={product ?? Mini.Slug}&quantity={quantity}&from={from}&to={to}";

    [Fact]
    public async Task The_answer_has_the_band_and_the_list_price_for_the_period_in_the_branchs_currency()
    {
        await Api.CreateAssetAsync(Mini, World.Auckland, "EXC-0003");
        using var client = CreateClient();

        var auckland = await GetAsync<PublicAvailability>(client, Query());
        var sydney = await GetAsync<PublicAvailability>(client, Query(branch: "sydney"));

        Assert.Equal(
            ("auckland", Mini.Slug, 1, PublicAvailabilityBand.Available),
            (auckland.Branch, auckland.Product, auckland.Quantity, auckland.Band));
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 8, 0, 0, TimeSpan.FromHours(13)), auckland.From);
        Assert.Equal(TimeSpan.FromHours(13), auckland.To.Offset);
        Assert.Equal(
            new PublicPrice(Currency.NZD, false, 3, Nzd("540.00"), 0.15m, Nzd("81.00"), Nzd("621.00")),
            auckland.Price);
        Assert.Equal(
            new PublicPrice(Currency.AUD, false, 3, Aud("510.00"), 0.10m, Aud("51.00"), Aud("561.00")),
            sydney.Price);
        Assert.Equal(PublicAvailabilityBand.Few, sydney.Band);
    }

    [Fact]
    public async Task The_price_is_for_the_quantity_and_never_has_a_customers_discount()
    {
        await Api.CreateCustomerPriceListAsync("Harbour's own", Account, new DateOnly(2027, 1, 1), rates: [PricingTestData.Rate(Mini, 100)]);
        using var client = CreateClient();

        var two = await GetAsync<PublicAvailability>(client, Query(quantity: 2));

        Assert.Equal((Nzd("1080.00"), Nzd("1242.00")), (two.Price!.Subtotal, two.Price.Total));
    }

    [Fact]
    public async Task Holds_and_orders_lower_the_band_and_no_count_is_given()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var client = CreateClient();

        var before = await client.GetAsync(new Uri(Query(), UriKind.Relative), Ct);
        await HoldAsync(staff);
        var oneHeld = await GetAsync<PublicAvailability>(client, Query());
        var twoAsked = await GetAsync<PublicAvailability>(client, Query(quantity: 2));
        await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        var noneLeft = await GetAsync<PublicAvailability>(client, Query());
        var afterTheReturn = await GetAsync<PublicAvailability>(client, Query(from: "2027-03-05T08:00", to: "2027-03-05T17:00"));

        using var json = JsonDocument.Parse(await before.Content.ReadAsStringAsync(Ct));
        Assert.Equal(
            ["band", "branch", "from", "price", "product", "quantity", "to"],
            json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Few", json.RootElement.GetProperty("band").GetString());
        Assert.Equal(
            [PublicAvailabilityBand.Few, PublicAvailabilityBand.None, PublicAvailabilityBand.None, PublicAvailabilityBand.Few],
            new[] { oneHeld.Band, twoAsked.Band, noneLeft.Band, afterTheReturn.Band });
    }

    [Fact]
    public async Task A_product_without_a_rate_at_the_branch_has_no_price()
    {
        var breakers = await Api.CreateCategoryAsync("Breakers");
        var breaker = await Api.CreateProductAsync(breakers, "BRK-01", "Rock breaker");
        await Api.CreateAssetAsync(breaker, World.Auckland, "BRK-0001");
        using var client = CreateClient();

        var answer = await GetAsync<PublicAvailability>(client, Query(product: breaker.Slug));

        Assert.Equal((PublicAvailabilityBand.Few, null), (answer.Band, answer.Price));
    }

    [Fact]
    public async Task A_product_with_no_unit_at_the_branch_is_none()
    {
        using var client = CreateClient();

        var answer = await GetAsync<PublicAvailability>(client, Query(branch: "hamilton", product: Loader.Slug));

        Assert.Equal(PublicAvailabilityBand.None, answer.Band);
    }

    [Fact]
    public async Task The_answer_is_never_cached()
    {
        using var client = CreateClient();

        var ok = await client.GetAsync(new Uri(Query(), UriKind.Relative), Ct);
        var invalid = await client.GetAsync(new Uri(Query(quantity: 0), UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.All([ok, invalid], response => Assert.True(response.Headers.CacheControl?.NoStore));
    }

    public static TheoryData<string, string, string> Invalid => new()
    {
        { "branch=no-such-branch", "branch", "Choose a branch." },
        { "product=no-such-product", "product", "Choose a product." },
        { "product=inactive", "product", "Choose a product." },
        { "quantity=0", "quantity", "Ask for 1 to 20 units." },
        { "quantity=21", "quantity", "Ask for 1 to 20 units." },
        { "from=2027-03-01T08:00", "from", "Choose a pickup that is not in the past." },
        { "from=2028-03-06T08:00&to=2028-03-07T08:00", "from", "Choose a pickup within 365 days." },
        { "from=2027-03-07T08:00&to=2027-03-08T17:00", "from", "The branch is closed on Sun 7 Mar 2027." },
        { "to=2027-03-02T18:00", "to", "" },
        { "to=2027-03-02T07:00", "to", "End after the start." },
        { "from=2027-03-02T08:00:30", "from", HoldRules.LocalTimeMessage },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task A_period_or_choice_that_breaks_the_rules_is_a_field_error(string change, string field, string message)
    {
        await Api.CreateProductAsync(await Api.CreateCategoryAsync("Old"), "OLD-01", "Inactive", isActive: false);
        using var client = CreateClient();
        var query = new Dictionary<string, string>
        {
            ["branch"] = "auckland",
            ["product"] = Mini.Slug,
            ["quantity"] = "1",
            ["from"] = Tomorrow8,
            ["to"] = Thursday17,
        };
        foreach (var pair in change.Split('&'))
        {
            var parts = pair.Split('=');
            query[parts[0]] = parts[1];
        }

        var response = await client.GetAsync(
            new Uri("/api/public/availability?" + string.Join("&", query.Select(q => $"{q.Key}={q.Value}")), UriKind.Relative), Ct);

        await AssertFieldError(response, field);
        if (message.Length > 0)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
        }
    }

    private async Task HoldAsync(HttpClient staff) =>
        await (await staff.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Mini.Id, quantity = 1, startAt = Tomorrow8, endAt = Thursday17 }))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);

    private static Money Aud(string amount) => new(amount, Currency.AUD);
}

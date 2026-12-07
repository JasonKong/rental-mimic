using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.PricingTestData;

namespace RentalMimic.IntegrationTests.Pricing;

/// <summary>
/// Every role against every pricing endpoint: everyone signed in reads price lists, customers'
/// lists among them (M9), and gets quotes; only admins change price lists or adjust rates.
/// </summary>
public sealed class PricingAuthorizationTests(ApiFactory api) : ApiTest(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Rows =
    [
        //                                 Admin OwnMgr OtherMgr Staff Anon
        ("GET /price-lists",                [200, 200, 200, 200, 401]),
        ("GET /price-lists/north",          [200, 200, 200, 200, 401]),
        ("POST /price-lists",               [201, 403, 403, 403, 401]),
        ("PUT /price-lists/north",          [200, 403, 403, 403, 401]),
        ("PUT /price-lists/north/rates",    [200, 403, 403, 403, 401]),
        ("POST /price-lists/north/copy",    [201, 403, 403, 403, 401]),
        ("GET /price-lists?customerId",     [200, 200, 200, 200, 401]),
        ("GET /price-lists/customer",       [200, 200, 200, 200, 401]),
        ("POST /price-lists customer",      [201, 403, 403, 403, 401]),
        ("PUT /price-lists/customer",       [200, 403, 403, 403, 401]),
        ("PUT /price-lists/customer/rates", [200, 403, 403, 403, 401]),
        ("POST /price-lists/customer/copy", [201, 403, 403, 403, 401]),
        ("POST /pricing/quote",             [200, 200, 200, 200, 401]),
        ("POST /pricing/adjust-rates",      [200, 403, 403, 403, 401]),
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        var world = await Api.CreateWorldAsync();
        var excavators = await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving"));
        var mini = await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator");
        var north = await Api.CreatePriceListAsync("North 2027", world.North, new DateOnly(2027, 3, 1), rates: [Rate(mini, 180)]);
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example");
        var own = await Api.CreateCustomerPriceListAsync("Harbour 2027", harbour, new DateOnly(2027, 3, 1), rates: [Rate(mini, 160)]);
        using var client = await ClientForAsync(actor);
        var url = $"/api/price-lists/{north.Id}";
        var etag = HttpTestExtensions.ETagOf(north.RowVersion);
        var ownUrl = $"/api/price-lists/{own.Id}";
        var ownEtag = HttpTestExtensions.ETagOf(own.RowVersion);

        var response = endpoint switch
        {
            "GET /price-lists" => await client.SendJsonAsync(HttpMethod.Get, "/api/price-lists"),
            "GET /price-lists/north" => await client.SendJsonAsync(HttpMethod.Get, url),
            "POST /price-lists" => await client.SendJsonAsync(
                HttpMethod.Post, "/api/price-lists", new { name = "Default", currency = "NZD", validFrom = "2027-03-01" }),
            "PUT /price-lists/north" => await client.SendJsonAsync(
                HttpMethod.Put, url, new { name = "North", validFrom = "2027-03-01" }, etag),
            "PUT /price-lists/north/rates" => await client.SendJsonAsync(
                HttpMethod.Put,
                $"{url}/rates",
                new { rates = new[] { new { productId = mini.Id, dayRate = "190", weekRate = "760", monthRate = "2280", minimumCharge = "0" } } },
                etag),
            "POST /price-lists/north/copy" => await client.SendJsonAsync(
                HttpMethod.Post, $"{url}/copy", new { name = "North 2028", validFrom = "2028-01-01" }),
            "GET /price-lists?customerId" => await client.SendJsonAsync(HttpMethod.Get, $"/api/price-lists?customerId={harbour.Id}"),
            "GET /price-lists/customer" => await client.SendJsonAsync(HttpMethod.Get, ownUrl),
            "POST /price-lists customer" => await client.SendJsonAsync(
                HttpMethod.Post, "/api/price-lists", new { name = "Harbour AUD", currency = "AUD", validFrom = "2027-03-01", customerId = harbour.Id }),
            "PUT /price-lists/customer" => await client.SendJsonAsync(
                HttpMethod.Put, ownUrl, new { name = "Harbour", validFrom = "2027-03-01" }, ownEtag),
            "PUT /price-lists/customer/rates" => await client.SendJsonAsync(
                HttpMethod.Put,
                $"{ownUrl}/rates",
                new { rates = new[] { new { productId = mini.Id, dayRate = "150", weekRate = "600", monthRate = "1800", minimumCharge = "0" } } },
                ownEtag),
            "POST /price-lists/customer/copy" => await client.SendJsonAsync(
                HttpMethod.Post, $"{ownUrl}/copy", new { name = "Harbour 2028", validFrom = "2028-01-01" }),
            "POST /pricing/quote" => await client.SendJsonAsync(
                HttpMethod.Post,
                "/api/pricing/quote",
                new { branchId = world.Auckland.Id, pickupAt = "2027-03-02T08:00", returnAt = "2027-03-03T08:00", lines = new[] { new { productId = mini.Id, quantity = 1 } } }),
            "POST /pricing/adjust-rates" => await client.SendJsonAsync(
                HttpMethod.Post,
                "/api/pricing/adjust-rates",
                new { percent = 10, rates = new[] { new { productId = mini.Id, dayRate = "180", weekRate = "720", monthRate = "2160", minimumCharge = "0" } } }),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }
}

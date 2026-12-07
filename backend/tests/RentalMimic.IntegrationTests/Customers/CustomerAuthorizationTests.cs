using RentalMimic.Api.Modules.Customers;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Customers;

/// <summary>
/// Every role against every customer endpoint. Customers belong to the whole company, so every
/// signed-in user reads, adds and changes them; only admins give or change a discount. Admins
/// and region managers, of any region, lock and unlock a customer's online login (M12).
/// </summary>
public sealed class CustomerAuthorizationTests(ApiFactory api) : ApiTest(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Rows =
    [
        //                                   Admin OwnMgr OtherMgr Staff Anon
        ("GET /customers",                    [200, 200, 200, 200, 401]),
        ("GET /customers/harbour",            [200, 200, 200, 200, 401]),
        ("POST /customers",                   [201, 201, 201, 201, 401]),
        ("POST /customers with a discount",   [201, 403, 403, 403, 401]),
        ("PUT /customers/harbour",            [200, 200, 200, 200, 401]),
        ("PUT /customers/harbour discount",   [200, 403, 403, 403, 401]),
        ("POST /customers/harbour/login/lock",   [200, 200, 200, 403, 401]),
        ("POST /customers/harbour/login/unlock", [200, 200, 200, 403, 401]),
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        await Api.CreateWorldAsync();
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 10);
        await Api.CreateCustomerLoginAsync("accounts@harbour.example", harbour.Id);
        using var client = await ClientForAsync(actor);
        var url = $"/api/customers/{harbour.Id}";
        var etag = HttpTestExtensions.ETagOf(harbour.RowVersion);

        var response = endpoint switch
        {
            "GET /customers" => await client.SendJsonAsync(HttpMethod.Get, "/api/customers"),
            "GET /customers/harbour" => await client.SendJsonAsync(HttpMethod.Get, url),
            "POST /customers" => await client.SendJsonAsync(
                HttpMethod.Post, "/api/customers", new { name = "Ana Lee", type = "WalkIn", phone = "021 555 0100" }),
            "POST /customers with a discount" => await client.SendJsonAsync(
                HttpMethod.Post, "/api/customers", new { name = "Ridge Farms", type = "Account", email = "ops@ridge.example", discountPercent = 5 }),
            "PUT /customers/harbour" => await client.SendJsonAsync(
                HttpMethod.Put, url, Update(harbour, discountPercent: 10), etag),
            "PUT /customers/harbour discount" => await client.SendJsonAsync(
                HttpMethod.Put, url, Update(harbour, discountPercent: 0), etag),
            "POST /customers/harbour/login/lock" => await client.SendJsonAsync(HttpMethod.Post, $"{url}/login/lock"),
            "POST /customers/harbour/login/unlock" => await client.SendJsonAsync(HttpMethod.Post, $"{url}/login/unlock"),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }

    private static object Update(Customer customer, decimal discountPercent) => new
    {
        name = customer.Name + " Ltd",
        type = customer.Type.ToString(),
        email = customer.Email,
        discountPercent,
        isActive = true,
    };
}

using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Auth;

/// <summary>Every role against every user management endpoint and the audit log: only admins manage users and read the log.</summary>
public sealed class UserAuthorizationTests(ApiFactory api) : ApiTest(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Rows =
    [
        //                                   Admin OwnMgr OtherMgr Staff Anon
        ("GET /users",                        [200, 403, 403, 403, 401]),
        ("GET /users/hamilton",               [200, 403, 403, 403, 401]),
        ("POST /users",                       [201, 403, 403, 403, 401]),
        ("PUT /users/hamilton",               [200, 403, 403, 403, 401]),
        ("POST /users/hamilton/disable",      [200, 403, 403, 403, 401]),
        ("POST /users/hamilton/enable",       [200, 403, 403, 403, 401]),
        ("POST /users/hamilton/password",     [200, 403, 403, 403, 401]),
        ("DELETE /users/hamilton/two-factor", [200, 403, 403, 403, 401]),
        ("GET /audit",                        [200, 403, 403, 403, 401]),
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        var world = await Api.CreateWorldAsync();
        var hamilton = await Api.CreateUserAsync("ham.staff@example.test", UserRole.Staff, homeBranchId: world.Hamilton.Id);
        using var client = await ClientForAsync(actor);
        var url = $"/api/users/{hamilton.Id}";

        var response = endpoint switch
        {
            "GET /users" => await client.SendJsonAsync(HttpMethod.Get, "/api/users"),
            "GET /users/hamilton" => await client.SendJsonAsync(HttpMethod.Get, url),
            "POST /users" => await client.SendJsonAsync(HttpMethod.Post, "/api/users", new
            {
                email = "new@example.test",
                displayName = "New",
                role = "Staff",
                password = "Long-enough-1",
                homeBranchId = world.Hamilton.Id,
            }),
            "PUT /users/hamilton" => await client.SendJsonAsync(
                HttpMethod.Put,
                url,
                new { displayName = "Hamilton Staff", role = "Staff", homeBranchId = world.Hamilton.Id },
                $"\"{hamilton.ConcurrencyStamp}\""),
            "POST /users/hamilton/disable" => await client.SendJsonAsync(HttpMethod.Post, url + "/disable"),
            "POST /users/hamilton/enable" => await client.SendJsonAsync(HttpMethod.Post, url + "/enable"),
            "POST /users/hamilton/password" => await client.SendJsonAsync(HttpMethod.Post, url + "/password", new { password = "Long-enough-1" }),
            "DELETE /users/hamilton/two-factor" => await client.SendJsonAsync(HttpMethod.Delete, url + "/two-factor"),
            "GET /audit" => await client.SendJsonAsync(HttpMethod.Get, "/api/audit"),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }
}

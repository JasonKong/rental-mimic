using System.Net;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Branches;

/// <summary>
/// Every role against every write endpoint of regions and branches, aimed at Auckland and the
/// North region. "Own manager" manages North; "other manager" manages Australia; staff work at
/// Auckland. Reads are open to every signed-in user, including outside their own scope.
/// </summary>
public sealed class AuthorizationMatrixTests(ApiFactory api) : ApiTest(api)
{
    public enum Actor
    {
        Admin,
        OwnManager,
        OtherManager,
        Staff,
        Anonymous,
    }

    private static readonly (string Endpoint, int[] Expected)[] Writes =
    [
        //                                         Admin OwnMgr OtherMgr Staff Anon
        ("POST /regions",                           [201, 403, 403, 403, 401]),
        ("PUT /regions/north",                      [200, 403, 403, 403, 401]),
        ("POST /branches",                          [201, 403, 403, 403, 401]),
        ("PUT /branches/auckland",                  [200, 403, 403, 403, 401]),
        ("PUT /branches/auckland/opening-hours",    [200, 200, 403, 403, 401]),
        ("POST /branches/auckland/closures",        [201, 201, 403, 403, 401]),
        ("DELETE /branches/auckland/closures/x",    [204, 204, 403, 403, 401]),
        ("POST /regions/north/closures",            [200, 200, 403, 403, 401]),
    ];

    private static readonly string[] Reads =
    [
        "/api/regions",
        "/api/regions/{australia}",
        "/api/branches",
        "/api/branches/{sydney}",
        "/api/branches/{sydney}/opening-hours",
        "/api/branches/{sydney}/closures",
        "/api/branches/{sydney}/calendar?from=2027-03-01&to=2027-03-07",
    ];

    public static TheoryData<string, Actor, int> WriteCases()
    {
        var data = new TheoryData<string, Actor, int>();
        foreach (var (endpoint, expected) in Writes)
        {
            foreach (var actor in Enum.GetValues<Actor>())
            {
                data.Add(endpoint, actor, expected[(int)actor]);
            }
        }

        return data;
    }

    public static TheoryData<string, Actor, int> ReadCases()
    {
        var data = new TheoryData<string, Actor, int>();
        foreach (var path in Reads)
        {
            data.Add(path, Actor.Staff, 200);
            data.Add(path, Actor.Anonymous, 401);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(WriteCases))]
    public async Task Each_role_may_write_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        var world = await Api.CreateWorldAsync();
        var closure = new BranchClosure { BranchId = world.Auckland.Id, Date = new DateOnly(2027, 1, 1), Reason = "New Year's Day" };
        await Api.SaveAsync(closure);
        using var client = await ClientForAsync(actor);

        var response = await SendWriteAsync(client, endpoint, world, closure.Id);

        await AssertStatusAsync(response, expected);
    }

    [Theory]
    [MemberData(nameof(ReadCases))]
    public async Task Every_signed_in_user_may_read_and_nobody_else(string path, Actor actor, int expected)
    {
        var world = await Api.CreateWorldAsync();
        using var client = await ClientForAsync(actor);
        var url = path
            .Replace("{australia}", world.Australia.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{sydney}", world.Sydney.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var response = await client.SendJsonAsync(HttpMethod.Get, url);

        await AssertStatusAsync(response, expected);
    }

    private async Task<HttpClient> ClientForAsync(Actor actor) => actor switch
    {
        Actor.Admin => await SignedInClientAsync(TestData.AdminEmail),
        Actor.OwnManager => await SignedInClientAsync(TestData.NorthManagerEmail),
        Actor.OtherManager => await SignedInClientAsync(TestData.AustraliaManagerEmail),
        Actor.Staff => await SignedInClientAsync(TestData.AucklandStaffEmail),
        _ => CreateClient(),
    };

    private static Task<HttpResponseMessage> SendWriteAsync(HttpClient client, string endpoint, World world, int closureId)
    {
        var holiday = new ClosureRequest(new DateOnly(2027, 4, 26), "Anzac Day");
        var auckland = $"/api/branches/{world.Auckland.Id}";
        return endpoint switch
        {
            "POST /regions" => client.SendJsonAsync(
                HttpMethod.Post, "/api/regions", new { code = "CEN", name = "Central", currency = "NZD", taxRate = 0.15m }),
            "PUT /regions/north" => client.SendJsonAsync(
                HttpMethod.Put, $"/api/regions/{world.North.Id}", new { name = "North Island", currency = "NZD", taxRate = 0.15m }),
            "POST /branches" => client.SendJsonAsync(HttpMethod.Post, "/api/branches", BranchTests.NewBranch(world.North.Id)),
            "PUT /branches/auckland" => client.SendJsonAsync(
                HttpMethod.Put, auckland, BranchTests.Update(world.North.Id, "Auckland Central"), HttpTestExtensions.ETagOf(world.Auckland.RowVersion)),
            "PUT /branches/auckland/opening-hours" => client.SendJsonAsync(HttpMethod.Put, auckland + "/opening-hours", ScheduleTests.StandardWeek()),
            "POST /branches/auckland/closures" => client.SendJsonAsync(HttpMethod.Post, auckland + "/closures", holiday),
            "DELETE /branches/auckland/closures/x" => client.SendJsonAsync(HttpMethod.Delete, $"{auckland}/closures/{closureId}"),
            "POST /regions/north/closures" => client.SendJsonAsync(HttpMethod.Post, $"/api/regions/{world.North.Id}/closures", holiday),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };
    }

    private static async Task AssertStatusAsync(HttpResponseMessage response, int expected)
    {
        switch (expected)
        {
            case 401:
                await AssertProblem(response, HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
                break;
            case 403:
                await AssertProblem(response, HttpStatusCode.Forbidden, "FORBIDDEN");
                break;
            default:
                var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                Assert.True((int)response.StatusCode == expected, $"Expected {expected}, got {(int)response.StatusCode}: {body}");
                break;
        }
    }
}

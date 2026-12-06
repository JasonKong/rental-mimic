using System.Net;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// The people an authorization matrix tries, as seen from Auckland in the North region (see
/// <see cref="World"/>): "own manager" manages North, "other manager" manages Australia, and staff
/// work at Auckland.
/// </summary>
public enum Actor
{
    Admin,
    OwnManager,
    OtherManager,
    Staff,
    Anonymous,
}

public static class MatrixAssert
{
    /// <summary>401 and 403 must be problems with their codes; any other status is compared as it is.</summary>
    public static async Task StatusAsync(HttpResponseMessage response, int expected)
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

    /// <summary>One case per endpoint and actor, from rows of expected statuses in <see cref="Actor"/> order.</summary>
    public static TheoryData<string, Actor, int> Cases(IEnumerable<(string Endpoint, int[] Expected)> rows)
    {
        var data = new TheoryData<string, Actor, int>();
        foreach (var (endpoint, expected) in rows)
        {
            foreach (var actor in Enum.GetValues<Actor>())
            {
                data.Add(endpoint, actor, expected[(int)actor]);
            }
        }

        return data;
    }
}

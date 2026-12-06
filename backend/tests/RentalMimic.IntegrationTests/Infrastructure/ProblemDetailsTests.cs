using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.IntegrationTests.Infrastructure;

public sealed class ProblemDetailsTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "staff@example.test";

    [Fact]
    public async Task An_unknown_route_is_a_404_problem_with_a_code()
    {
        await Api.CreateUserAsync(Email, UserRole.Staff, homeBranchId: 10);
        using var client = await SignedInClientAsync(Email);

        var response = await client.GetAsync(new Uri("/api/no-such-thing", UriKind.Relative), Ct);

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task A_wrong_method_is_a_405_problem_with_a_code()
    {
        await Api.CreateUserAsync(Email, UserRole.Staff, homeBranchId: 10);
        using var client = await SignedInClientAsync(Email);

        var response = await client.PostAsJsonAsync("/api/health", new { }, Ct);

        await AssertProblem(response, HttpStatusCode.MethodNotAllowed, "METHOD_NOT_ALLOWED");
    }

    [Fact]
    public async Task Before_sign_in_an_unknown_route_is_401_so_routes_are_not_revealed()
    {
        using var client = CreateClient();

        var response = await client.GetAsync(new Uri("/api/no-such-thing", UriKind.Relative), Ct);

        await AssertProblem(response, HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    internal static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal((int)status, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }
}

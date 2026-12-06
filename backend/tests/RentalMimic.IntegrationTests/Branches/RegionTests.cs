using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Branches;

public sealed class RegionTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Regions_are_listed_by_code_with_their_branch_counts()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var regions = await (await client.SendJsonAsync(HttpMethod.Get, "/api/regions")).ReadOkJsonAsync<List<RegionResponse>>();

        Assert.Equal(
            [("AUS", "Australia", Currency.AUD, 0.10m, 1), ("NTH", "North", Currency.NZD, 0.15m, 2)],
            regions.Select(r => (r.Code, r.Name, r.Currency, r.TaxRate, r.BranchCount)));
    }

    [Fact]
    public async Task A_region_is_read_by_id()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var region = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/regions/{world.Australia.Id}")).ReadOkJsonAsync<RegionResponse>();
        var missing = await client.SendJsonAsync(HttpMethod.Get, $"/api/regions/{world.Australia.Id + 1000}");

        Assert.Equal(("AUS", Currency.AUD), (region.Code, region.Currency));
        await AssertProblem(missing, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task An_admin_creates_a_region_and_the_audit_columns_are_filled()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Post, "/api/regions", new { code = "CEN", name = " Central ", currency = "NZD", taxRate = 0.15m });

        var created = await response.ReadOkJsonAsync<RegionResponse>(HttpStatusCode.Created);
        Assert.Equal(("CEN", "Central", 0), (created.Code, created.Name, created.BranchCount));
        Assert.Equal($"/api/regions/{created.Id}", response.Headers.Location?.OriginalString);
        var stored = await Api.QueryAsync(db => db.Set<Region>().SingleAsync(r => r.Id == created.Id, Ct));
        Assert.Equal((ApiFactory.StartTime, world.Admin.Id), (stored.CreatedAt, stored.CreatedBy));
    }

    [Theory]
    [InlineData("nth", "North", "0.15", "code")]
    [InlineData("NRTH", "North", "0.15", "code")]
    [InlineData("NT1", "North", "0.15", "code")]
    [InlineData("CEN", "", "0.15", "name")]
    [InlineData("CEN", "Central", "1", "taxRate")]
    [InlineData("CEN", "Central", "-0.01", "taxRate")]
    [InlineData("CEN", "Central", "0.12345", "taxRate")]
    public async Task Invalid_region_fields_are_field_errors(string code, string name, string taxRate, string field)
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Post,
            "/api/regions",
            new { code, name, currency = "NZD", taxRate = decimal.Parse(taxRate, CultureInfo.InvariantCulture) });

        await AssertFieldError(response, field);
    }

    [Fact]
    public async Task A_region_code_that_is_already_used_is_a_field_error()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Post, "/api/regions", new { code = "NTH", name = "North again", currency = "NZD", taxRate = 0.15m });

        await AssertFieldError(response, "code");
    }

    [Fact]
    public async Task A_missing_field_a_wrong_json_type_or_an_unknown_currency_is_a_bad_request()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var missing = await client.SendJsonAsync(HttpMethod.Post, "/api/regions", new { code = "CEN", name = "Central", taxRate = 0.15m });
        var unknown = await client.SendJsonAsync(
            HttpMethod.Post, "/api/regions", new { code = "CEN", name = "Central", currency = "EUR", taxRate = 0.15m });
        var asNumber = await client.SendJsonAsync(
            HttpMethod.Post, "/api/regions", new { code = "CEN", name = "Central", currency = 0, taxRate = 0.15m });
        var rateAsString = await client.SendJsonAsync(
            HttpMethod.Post, "/api/regions", new { code = "CEN", name = "Central", currency = "NZD", taxRate = "0.15" });

        await AssertProblem(missing, HttpStatusCode.BadRequest, "BAD_REQUEST");
        await AssertProblem(unknown, HttpStatusCode.BadRequest, "BAD_REQUEST");
        await AssertProblem(asNumber, HttpStatusCode.BadRequest, "BAD_REQUEST");
        await AssertProblem(rateAsString, HttpStatusCode.BadRequest, "BAD_REQUEST");
    }

    [Fact]
    public async Task An_admin_updates_a_region_but_not_its_code()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        Api.Time.Advance(TimeSpan.FromHours(1));

        var updated = await (await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/regions/{world.North.Id}",
            new { code = "XXX", name = "North Island", currency = "NZD", taxRate = 0.125m })).ReadOkJsonAsync<RegionResponse>();

        Assert.Equal(("NTH", "North Island", 0.125m, 2), (updated.Code, updated.Name, updated.TaxRate, updated.BranchCount));
        var stored = await Api.QueryAsync(db => db.Set<Region>().SingleAsync(r => r.Id == world.North.Id, Ct));
        Assert.Equal((ApiFactory.StartTime.AddHours(1), world.Admin.Id), (stored.UpdatedAt, stored.UpdatedBy));
    }

    [Fact]
    public async Task Updating_a_region_that_does_not_exist_is_404()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put, $"/api/regions/{world.North.Id + 1000}", new { name = "Nowhere", currency = "NZD", taxRate = 0.15m });

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }
}

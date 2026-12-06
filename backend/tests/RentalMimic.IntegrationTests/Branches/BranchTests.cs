using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Branches;

public sealed class BranchTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Branches_are_listed_by_code_a_page_at_a_time()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var first = await ListAsync(client, "?pageSize=2");
        var second = await ListAsync(client, "?pageSize=2&page=2");

        Assert.Equal(["AKL01", "HAM01"], first.Items.Select(b => b.Code));
        Assert.Equal((1, 2, 3), (first.Page, first.PageSize, first.Total));
        Assert.Equal(["SYD01"], second.Items.Select(b => b.Code));
        Assert.Equal("Australia", second.Items[0].RegionName);
    }

    [Fact]
    public async Task Paging_values_out_of_range_are_clamped()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var page = await ListAsync(client, "?page=0&pageSize=500");

        Assert.Equal((1, Paging.MaxPageSize, 3), (page.Page, page.PageSize, page.Total));
    }

    [Fact]
    public async Task Branches_filter_by_region_search_and_active()
    {
        var world = await Api.CreateWorldAsync();
        await Api.CreateBranchAsync(world.North, "WLG01", "Wellington", isActive: false);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        Assert.Equal(["AKL01", "HAM01", "WLG01"], Codes(await ListAsync(client, $"?regionId={world.North.Id}")));
        Assert.Equal(["SYD01"], Codes(await ListAsync(client, "?q=ydne")));
        Assert.Equal(["HAM01"], Codes(await ListAsync(client, "?q=ham01")));
        Assert.Equal(["WLG01"], Codes(await ListAsync(client, "?active=false")));
        Assert.Equal(["AKL01", "HAM01"], Codes(await ListAsync(client, $"?active=true&regionId={world.North.Id}")));
    }

    [Fact]
    public async Task A_branch_is_read_with_its_version_as_an_etag()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/branches/{world.Sydney.Id}");

        var branch = await response.ReadOkJsonAsync<BranchResponse>();
        Assert.Equal(("SYD01", "AUS", Currency.AUD, "Australia/Sydney"), (branch.Code, branch.RegionCode, branch.Currency, branch.TimeZoneId));
        Assert.Equal(HttpTestExtensions.ETagOf(world.Sydney.RowVersion), response.Headers.ETag?.ToString());
        Assert.Equal(Convert.ToBase64String(world.Sydney.RowVersion), branch.Version);
    }

    [Fact]
    public async Task A_branch_that_does_not_exist_is_404()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/branches/{world.Sydney.Id + 1000}");

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task An_admin_creates_a_branch()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/branches", NewBranch(world.North.Id));

        var created = await response.ReadOkJsonAsync<BranchResponse>(HttpStatusCode.Created);
        Assert.Equal(("WHG01", "Whangarei", "NTH", true), (created.Code, created.Name, created.RegionCode, created.IsActive));
        Assert.Equal($"/api/branches/{created.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal($"\"{created.Version}\"", response.Headers.ETag?.ToString());
    }

    [Theory]
    [InlineData("code", "akl02")]
    [InlineData("code", "AKL2")]
    [InlineData("code", "AKL002")]
    [InlineData("timeZoneId", "New Zealand Standard Time")]
    [InlineData("timeZoneId", "pacific/auckland")]
    [InlineData("timeZoneId", "Mars/Olympus_Mons")]
    [InlineData("name", "")]
    [InlineData("addressLine", " ")]
    [InlineData("phone", "call me")]
    [InlineData("postcode", "12345678901")]
    public async Task Invalid_branch_fields_are_field_errors(string field, string value)
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var body = NewBranch(world.North.Id);
        body[field] = value;

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/branches", body);

        await AssertFieldError(response, field);
    }

    [Fact]
    public async Task A_branch_code_that_is_already_used_is_a_field_error()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var body = NewBranch(world.North.Id);
        body["code"] = "AKL01";

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/branches", body);

        await AssertFieldError(response, "code");
    }

    [Fact]
    public async Task Of_20_parallel_creates_with_one_code_exactly_one_succeeds_and_the_rest_are_field_errors()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        // Requests that pass the duplicate check together reach the unique index, which stops all
        // but one; the API answers those with the same field error as the check.
        var responses = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => client.SendJsonAsync(HttpMethod.Post, "/api/branches", NewBranch(world.North.Id))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        foreach (var response in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            await AssertFieldError(response, "code");
        }

        Assert.Equal(1, await Api.QueryAsync(db => db.Set<Branch>().CountAsync(b => b.Code == "WHG01", Ct)));
    }

    [Fact]
    public async Task A_region_that_does_not_exist_is_a_field_error()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/branches", NewBranch(world.North.Id + 1000));

        await AssertFieldError(response, "regionId");
    }

    [Fact]
    public async Task An_update_with_the_current_version_saves_and_returns_a_new_version()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/branches/{world.Hamilton.Id}",
            Update(world.Australia.Id, "Hamilton East", isActive: false),
            HttpTestExtensions.ETagOf(world.Hamilton.RowVersion));

        var updated = await response.ReadOkJsonAsync<BranchResponse>();
        Assert.Equal(("HAM01", "Hamilton East", "AUS", false), (updated.Code, updated.Name, updated.RegionCode, updated.IsActive));
        Assert.NotEqual(Convert.ToBase64String(world.Hamilton.RowVersion), updated.Version);
        Assert.Equal($"\"{updated.Version}\"", response.Headers.ETag?.ToString());
        var stored = await Api.QueryAsync(db => db.Set<Branch>().SingleAsync(b => b.Id == world.Hamilton.Id, Ct));
        Assert.Equal(world.Admin.Id, stored.UpdatedBy);
    }

    [Fact]
    public async Task An_update_without_if_match_is_428()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Put, $"/api/branches/{world.Hamilton.Id}", Update(world.North.Id, "Hamilton"));

        await AssertProblem(response, HttpStatusCode.PreconditionRequired, "VERSION_REQUIRED");
    }

    [Fact]
    public async Task An_update_with_a_stale_version_is_412_and_changes_nothing()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var loaded = HttpTestExtensions.ETagOf(world.Hamilton.RowVersion);
        var first = await client.SendJsonAsync(HttpMethod.Put, $"/api/branches/{world.Hamilton.Id}", Update(world.North.Id, "First"), loaded);

        var second = await client.SendJsonAsync(HttpMethod.Put, $"/api/branches/{world.Hamilton.Id}", Update(world.North.Id, "Second"), loaded);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertProblem(second, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        var stored = await Api.QueryAsync(db => db.Set<Branch>().SingleAsync(b => b.Id == world.Hamilton.Id, Ct));
        Assert.Equal("First", stored.Name);
    }

    [Fact]
    public async Task Updating_a_branch_that_does_not_exist_is_404()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put, $"/api/branches/{world.Hamilton.Id + 1000}", Update(world.North.Id, "Nowhere"), "\"AAAAAAAAB9E=\"");

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Moving_a_branch_to_a_region_that_does_not_exist_is_a_field_error()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/branches/{world.Hamilton.Id}",
            Update(world.North.Id + 1000, "Hamilton"),
            HttpTestExtensions.ETagOf(world.Hamilton.RowVersion));

        await AssertFieldError(response, "regionId");
    }

    private static async Task<PagedResult<BranchSummary>> ListAsync(HttpClient client, string query) =>
        await (await client.SendJsonAsync(HttpMethod.Get, "/api/branches" + query)).ReadOkJsonAsync<PagedResult<BranchSummary>>();

    private static List<string> Codes(PagedResult<BranchSummary> page) => page.Items.Select(b => b.Code).ToList();

    internal static Dictionary<string, object> NewBranch(int regionId) => new()
    {
        ["code"] = "WHG01",
        ["name"] = "Whangarei",
        ["regionId"] = regionId,
        ["timeZoneId"] = "Pacific/Auckland",
        ["addressLine"] = "12 Example Road",
        ["city"] = "Whangarei",
        ["postcode"] = "0110",
        ["phone"] = "+64 9 000 0000",
    };

    internal static object Update(int regionId, string name, bool isActive = true) => new
    {
        name,
        regionId,
        timeZoneId = "Pacific/Auckland",
        addressLine = "1 Test Street",
        city = "Hamilton",
        postcode = "3204",
        phone = "07 000 0000",
        isActive,
    };
}

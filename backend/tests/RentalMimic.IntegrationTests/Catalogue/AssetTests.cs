using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Catalogue;

public sealed class AssetTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Assets_are_listed_by_tag_a_page_at_a_time()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var first = await ListAsync(client, "?pageSize=3");
        var second = await ListAsync(client, "?pageSize=3&page=2");

        Assert.Equal(["EXC-0001", "EXC-0002", "EXC-0003"], first.Items.Select(a => a.AssetTag));
        Assert.Equal((1, 3, 5), (first.Page, first.PageSize, first.Total));
        Assert.Equal(["EXC-0004", "LDR-0001"], second.Items.Select(a => a.AssetTag));
        Assert.Equal(
            new AssetSummary(s.Loader.Id, "LDR-0001", s.Loader.ProductId, "LDR-1", "Compact loader", s.World.Sydney.Id, "SYD01", "SN-LDR-0001", AssetStatus.InService),
            second.Items[1]);
    }

    [Fact]
    public async Task Assets_filter_by_product_branch_status_and_search()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        Assert.Equal(["EXC-0001", "EXC-0002", "EXC-0003", "EXC-0004"], Tags(await ListAsync(client, $"?productId={s.Mini.Id}")));
        Assert.Equal(["EXC-0001", "EXC-0002", "EXC-0003"], Tags(await ListAsync(client, $"?branchId={s.World.Auckland.Id}")));
        Assert.Equal(["EXC-0002"], Tags(await ListAsync(client, "?status=UnderRepair")));
        Assert.Equal(["LDR-0001"], Tags(await ListAsync(client, "?q=ldr")));
        Assert.Equal(["EXC-0003"], Tags(await ListAsync(client, "?q=sn-exc-0003")));
        Assert.Equal(["EXC-0001", "EXC-0003"], Tags(await ListAsync(client, $"?branchId={s.World.Auckland.Id}&status=InService")));
    }

    [Fact]
    public async Task An_unknown_status_filter_is_a_bad_request()
    {
        await StockAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, "/api/assets?status=Lost"), HttpStatusCode.BadRequest, "BAD_REQUEST");
    }

    [Fact]
    public async Task An_asset_is_read_with_its_product_branch_region_and_version()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/assets/{s.Loader.Id}");

        var asset = await response.ReadOkJsonAsync<AssetResponse>();
        Assert.Equal(HttpTestExtensions.ETagOf(s.Loader.RowVersion), response.Headers.ETag?.ToString());
        Assert.Equal(
            new AssetResponse(
                s.Loader.Id, "LDR-0001", s.Loader.ProductId, "LDR-1", "Compact loader", s.World.Sydney.Id, "SYD01", "Sydney",
                s.World.Australia.Id, "Australia/Sydney", "SN-LDR-0001", AssetStatus.InService, new DateOnly(2026, 6, 1), Convert.ToBase64String(s.Loader.RowVersion)),
            asset);
    }

    [Fact]
    public async Task An_admin_adds_an_asset_in_service()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/assets", NewAsset(s.Mini.Id, s.World.Hamilton.Id) with { SerialNumber = " SN 77 " });

        var created = await response.ReadOkJsonAsync<AssetResponse>(HttpStatusCode.Created);
        Assert.Equal($"/api/assets/{created.Id}", response.Headers.Location?.ToString());
        Assert.Equal($"\"{created.Version}\"", response.Headers.ETag?.ToString());
        Assert.Equal(
            ("EXC-0100", "HAM01", "SN 77", AssetStatus.InService, new DateOnly(2027, 3, 1)),
            (created.AssetTag, created.BranchCode, created.SerialNumber, created.Status, created.AcquiredOn));
        var stored = await Api.QueryAsync(db => db.Set<Asset>().SingleAsync(a => a.Id == created.Id, Ct));
        Assert.Equal((ApiFactory.StartTime, s.World.Admin.Id), (stored.CreatedAt, stored.CreatedBy));
    }

    public static TheoryData<string, object, string> InvalidFields() => new()
    {
        { "lower-case tag", new { assetTag = "exc-0100" }, "assetTag" },
        { "short tag", new { assetTag = "EXC-100" }, "assetTag" },
        { "no product", new { productId = 0 }, "productId" },
        { "missing product", new { productId = 999_999 }, "productId" },
        { "no branch", new { branchId = 0 }, "branchId" },
        { "missing branch", new { branchId = 999_999 }, "branchId" },
        { "empty serial number", new { serialNumber = " " }, "serialNumber" },
        { "long serial number", new { serialNumber = new string('s', 51) }, "serialNumber" },
        { "acquired tomorrow", new { acquiredOn = "2027-03-02" }, "acquiredOn" },
    };

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Invalid_asset_fields_are_field_errors(string because, object change, string field)
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/assets", Merge(NewAsset(s.Mini.Id, s.World.Auckland.Id), change));

        Assert.False(string.IsNullOrEmpty(because));
        await AssertFieldError(response, field);
    }

    [Fact]
    public async Task Today_is_the_date_at_the_assets_branch()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        // At 11:30Z it is 00:30 on 2 March in Auckland (UTC+13) and 22:30 on 1 March in Sydney (UTC+11).
        Api.Time.SetUtcNow(new DateTimeOffset(2027, 3, 1, 11, 30, 0, TimeSpan.Zero));
        var secondOfMarch = new DateOnly(2027, 3, 2);

        var auckland = await client.SendJsonAsync(HttpMethod.Post, "/api/assets", NewAsset(s.Mini.Id, s.World.Auckland.Id) with { AcquiredOn = secondOfMarch });
        var sydney = await client.SendJsonAsync(
            HttpMethod.Post, "/api/assets", NewAsset(s.Mini.Id, s.World.Sydney.Id) with { AssetTag = "EXC-0101", AcquiredOn = secondOfMarch });

        Assert.Equal(HttpStatusCode.Created, auckland.StatusCode);
        await AssertFieldError(sydney, "acquiredOn");
    }

    [Fact]
    public async Task An_asset_tag_that_is_already_used_is_a_field_error()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/assets", NewAsset(s.Mini.Id, s.World.Auckland.Id) with { AssetTag = "LDR-0001" });

        await AssertFieldError(response, "assetTag");
    }

    [Fact]
    public async Task An_admin_corrects_the_serial_number_and_date_with_the_current_version()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/assets/{s.Loader.Id}";
        Api.Time.Advance(TimeSpan.FromHours(1));

        var missing = await client.SendJsonAsync(HttpMethod.Put, url, new { serialNumber = "X", acquiredOn = "2026-01-01" });
        var future = await client.SendJsonAsync(
            HttpMethod.Put, url, new { serialNumber = "X", acquiredOn = "2027-03-02" }, HttpTestExtensions.ETagOf(s.Loader.RowVersion));
        var response = await client.SendJsonAsync(
            HttpMethod.Put, url, new { serialNumber = " LD-2026-117 ", acquiredOn = "2026-01-15" }, HttpTestExtensions.ETagOf(s.Loader.RowVersion));
        var stale = await client.SendJsonAsync(
            HttpMethod.Put, url, new { serialNumber = "X", acquiredOn = "2026-01-01" }, HttpTestExtensions.ETagOf(s.Loader.RowVersion));

        await AssertProblem(missing, (HttpStatusCode)428, "VERSION_REQUIRED");
        await AssertFieldError(future, "acquiredOn");
        var updated = await response.ReadOkJsonAsync<AssetResponse>();
        Assert.Equal(("LD-2026-117", new DateOnly(2026, 1, 15), "LDR-0001"), (updated.SerialNumber, updated.AcquiredOn, updated.AssetTag));
        Assert.Equal($"\"{updated.Version}\"", response.Headers.ETag?.ToString());
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        var stored = await Api.QueryAsync(db => db.Set<Asset>().SingleAsync(a => a.Id == s.Loader.Id, Ct));
        Assert.Equal((ApiFactory.StartTime.AddHours(1), s.World.Admin.Id), (stored.UpdatedAt, stored.UpdatedBy));
    }

    [Fact]
    public async Task A_status_change_is_recorded_with_its_reason_time_and_author()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.NorthManagerEmail);
        var url = $"/api/assets/{s.Auckland1.Id}";
        Api.Time.Advance(TimeSpan.FromHours(2));

        var retired = await (await client.SendJsonAsync(
            HttpMethod.Post, url + "/status", new { status = "Retired", reason = " Written off " }, HttpTestExtensions.ETagOf(s.Auckland1.RowVersion)))
            .ReadOkJsonAsync<AssetResponse>();

        Assert.Equal(AssetStatus.Retired, retired.Status);
        var history = await (await client.SendJsonAsync(HttpMethod.Get, url + "/status-changes")).ReadOkJsonAsync<List<AssetStatusChangeResponse>>();
        Assert.Equal(
            [(AssetStatus.InService, AssetStatus.Retired, "Written off", ApiFactory.StartTime.AddHours(2), s.World.NorthManager.Id, "north.manager")],
            history.Select(h => (h.FromStatus, h.ToStatus, h.Reason, h.At, h.By, h.ByName)));
    }

    [Fact]
    public async Task A_unit_goes_under_repair_and_comes_back_through_its_repair_not_a_status_change()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/assets/{s.Auckland1.Id}/status";

        var toRepair = await client.SendJsonAsync(HttpMethod.Post, url, new { status = "UnderRepair", reason = "Leak" }, HttpTestExtensions.ETagOf(s.Auckland1.RowVersion));
        var underRepair = await Api.QueryAsync(db => db.Set<Asset>().SingleAsync(a => a.AssetTag == "EXC-0002", Ct));
        var fromRepair = await client.SendJsonAsync(HttpMethod.Post, $"/api/assets/{underRepair.Id}/status", new { status = "InService", reason = "Fixed" }, HttpTestExtensions.ETagOf(underRepair.RowVersion));

        await AssertProblem(toRepair, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        await AssertProblem(fromRepair, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<AssetStatusChange>().CountAsync(Ct)));
    }

    [Fact]
    public async Task Retired_is_final_and_a_change_must_change_the_status()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/assets/{s.Auckland1.Id}/status";

        var same = await client.SendJsonAsync(HttpMethod.Post, url, new { status = "InService", reason = "Checked" }, HttpTestExtensions.ETagOf(s.Auckland1.RowVersion));
        var retired = await (await client.SendJsonAsync(
            HttpMethod.Post, url, new { status = "Retired", reason = "Written off" }, HttpTestExtensions.ETagOf(s.Auckland1.RowVersion)))
            .ReadOkJsonAsync<AssetResponse>();
        var revived = await client.SendJsonAsync(HttpMethod.Post, url, new { status = "InService", reason = "Found it" }, $"\"{retired.Version}\"");

        await AssertFieldError(same, "status");
        await AssertProblem(revived, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Equal(1, await Api.QueryAsync(db => db.Set<AssetStatusChange>().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_status_change_needs_a_reason_and_the_current_version()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/assets/{s.Auckland1.Id}/status";
        var current = HttpTestExtensions.ETagOf(s.Auckland1.RowVersion);
        await Api.QueryAsync(db => db.Set<Asset>().Where(a => a.Id == s.Auckland1.Id)
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.SerialNumber, "Changed elsewhere"), Ct));

        await AssertFieldError(await client.SendJsonAsync(HttpMethod.Post, url, new { status = "Retired", reason = "" }, current), "reason");
        await AssertFieldError(
            await client.SendJsonAsync(HttpMethod.Post, url, new { status = "Retired", reason = new string('r', 201) }, current), "reason");
        await AssertProblem(await client.SendJsonAsync(HttpMethod.Post, url, new { status = "Retired", reason = "Leak" }), (HttpStatusCode)428, "VERSION_REQUIRED");
        await AssertProblem(
            await client.SendJsonAsync(HttpMethod.Post, url, new { status = "Retired", reason = "Leak" }, current),
            HttpStatusCode.PreconditionFailed,
            "STALE_VERSION");
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<AssetStatusChange>().CountAsync(Ct)));
    }

    [Fact]
    public async Task An_asset_that_does_not_exist_is_404()
    {
        await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, "/api/assets/999999"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, "/api/assets/999999/status-changes"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(
            await client.SendJsonAsync(HttpMethod.Put, "/api/assets/999999", new { serialNumber = "X", acquiredOn = "2026-01-01" }, "\"AAAAAAAAB9E=\""),
            HttpStatusCode.NotFound,
            "NOT_FOUND");
        await AssertProblem(
            await client.SendJsonAsync(HttpMethod.Post, "/api/assets/999999/status", new { status = "Retired", reason = "Gone" }, "\"AAAAAAAAB9E=\""),
            HttpStatusCode.NotFound,
            "NOT_FOUND");
    }

    internal sealed record Stock(World World, Product Mini, Asset Auckland1, Asset Loader);

    internal sealed record AssetRequest(string AssetTag, int ProductId, int BranchId, string SerialNumber, DateOnly AcquiredOn);

    internal static AssetRequest NewAsset(int productId, int branchId) => new("EXC-0100", productId, branchId, "SN-100", new DateOnly(2027, 3, 1));

    /// <summary>
    /// Mini excavators EXC-0001 to 0003 at Auckland (0002 under repair) and EXC-0004 at Hamilton;
    /// a compact loader LDR-0001 at Sydney.
    /// </summary>
    internal async Task<Stock> StockAsync()
    {
        var world = await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        var mini = await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator");
        var loader = await Api.CreateProductAsync(excavators, "LDR-1", "Compact loader");
        var first = await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0001");
        await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0002", AssetStatus.UnderRepair);
        await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0003");
        await Api.CreateAssetAsync(mini, world.Hamilton, "EXC-0004");
        var sydneyLoader = await Api.CreateAssetAsync(loader, world.Sydney, "LDR-0001");
        return new Stock(world, mini, first, sydneyLoader);
    }

    private static async Task<PagedResult<AssetSummary>> ListAsync(HttpClient client, string query) =>
        await (await client.SendJsonAsync(HttpMethod.Get, "/api/assets" + query)).ReadOkJsonAsync<PagedResult<AssetSummary>>();

    private static List<string> Tags(PagedResult<AssetSummary> page) => [.. page.Items.Select(a => a.AssetTag)];

    private static Dictionary<string, object?> Merge(AssetRequest request, object change)
    {
        var body = System.Text.Json.JsonSerializer.SerializeToElement(request, TestJson.Options)
            .EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        foreach (var property in change.GetType().GetProperties())
        {
            body[property.Name] = property.GetValue(change);
        }

        return body;
    }
}

using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Catalogue;

public sealed class ProductTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Products_are_listed_by_name_a_page_at_a_time_with_their_units()
    {
        var (world, c) = await CatalogueAsync();
        var mini = await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator");
        await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0001");
        await Api.CreateAssetAsync(mini, world.Sydney, "EXC-0002", AssetStatus.UnderRepair);
        await Api.CreateAssetAsync(mini, world.Sydney, "EXC-0003", AssetStatus.Retired);
        await Api.CreateProductAsync(c.Excavators, "EXC-55", "Midi excavator");
        await Api.CreateProductAsync(c.Loaders, "LDR-1", "Compact loader");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var first = await ListAsync(client, "?pageSize=2");
        var second = await ListAsync(client, "?pageSize=2&page=2");

        Assert.Equal(["Compact loader", "Midi excavator"], first.Items.Select(p => p.Name));
        Assert.Equal((1, 2, 3), (first.Page, first.PageSize, first.Total));
        var last = Assert.Single(second.Items);
        Assert.Equal(new ProductSummary(mini.Id, "EXC-17", "Mini excavator", c.Excavators.Id, "Excavators", true, 2), last);
    }

    [Theory]
    [InlineData("", "Compact loader,Midi excavator,Mini excavator")]
    [InlineData("?sort=name", "Compact loader,Midi excavator,Mini excavator")]
    [InlineData("?sort=-name", "Mini excavator,Midi excavator,Compact loader")]
    [InlineData("?sort=sku", "Midi excavator,Mini excavator,Compact loader")]
    [InlineData("?sort=-sku", "Compact loader,Mini excavator,Midi excavator")]
    public async Task Products_sort_by_name_or_sku_either_way(string query, string expected)
    {
        var (_, c) = await CatalogueAsync();
        await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator");
        await Api.CreateProductAsync(c.Excavators, "EXC-05", "Midi excavator");
        await Api.CreateProductAsync(c.Loaders, "LDR-1", "Compact loader");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var page = await ListAsync(client, query);

        Assert.Equal(expected.Split(','), page.Items.Select(p => p.Name));
    }

    [Fact]
    public async Task An_unknown_sort_is_a_field_error()
    {
        await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        await AssertFieldError(await client.SendJsonAsync(HttpMethod.Get, "/api/products?sort=price"), "sort");
    }

    [Fact]
    public async Task Products_filter_by_category_search_and_active()
    {
        var (_, c) = await CatalogueAsync();
        await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator");
        await Api.CreateProductAsync(c.Excavators, "EXC-55", "Midi excavator", isActive: false);
        await Api.CreateProductAsync(c.Loaders, "LDR-1", "Compact loader");
        await Api.CreateProductAsync(c.ScissorLifts, "SCL-8", "8 m scissor lift");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        Assert.Equal(["EXC-55", "EXC-17"], Skus(await ListAsync(client, $"?categoryId={c.Excavators.Id}")));
        Assert.Equal(["LDR-1", "EXC-55", "EXC-17"], Skus(await ListAsync(client, $"?categoryId={c.Earthmoving.Id}")));
        Assert.Equal(["EXC-55", "EXC-17"], Skus(await ListAsync(client, "?q=EXCAVATOR")));
        Assert.Equal(["SCL-8"], Skus(await ListAsync(client, "?q=scl")));
        Assert.Equal(["EXC-55"], Skus(await ListAsync(client, "?active=false")));
        Assert.Equal(["LDR-1", "EXC-17"], Skus(await ListAsync(client, $"?active=true&categoryId={c.Earthmoving.Id}")));
    }

    [Fact]
    public async Task A_product_is_read_with_its_categories_specs_and_version()
    {
        var (_, c) = await CatalogueAsync();
        var product = await Api.CreateProductAsync(
            c.Excavators, "EXC-17", "Mini excavator", turnaroundMinutes: 90, specs: [new("Operating weight", "1.7 t"), new("Dig depth", "2.3 m")]);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/products/{product.Id}");

        var read = await response.ReadOkJsonAsync<ProductResponse>();
        Assert.Equal(HttpTestExtensions.ETagOf(product.RowVersion), response.Headers.ETag?.ToString());
        Assert.Equal(Convert.ToBase64String(product.RowVersion), read.Version);
        Assert.Equal(
            (c.Excavators.Id, "Excavators", c.Earthmoving.Id, "Earthmoving", 90),
            (read.CategoryId, read.CategoryName, read.ParentCategoryId, read.ParentCategoryName, read.TurnaroundMinutes));
        Assert.Equal([new ProductSpec("Operating weight", "1.7 t"), new ProductSpec("Dig depth", "2.3 m")], read.Specs);
    }

    [Fact]
    public async Task An_admin_creates_a_product_in_a_subcategory()
    {
        var (world, c) = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/products", NewProduct(c.Excavators.Id) with
        {
            Name = "  Mini excavator ",
            Specs = [new(" Operating weight ", " 1.7 t ")],
        });

        var created = await response.ReadOkJsonAsync<ProductResponse>(HttpStatusCode.Created);
        Assert.Equal($"/api/products/{created.Id}", response.Headers.Location?.ToString());
        Assert.Equal($"\"{created.Version}\"", response.Headers.ETag?.ToString());
        Assert.Equal(("EXC-17", "Mini excavator", true), (created.Sku, created.Name, created.IsActive));
        Assert.Equal([new ProductSpec("Operating weight", "1.7 t")], created.Specs);
        var stored = await Api.QueryAsync(db => db.Set<Product>().SingleAsync(p => p.Id == created.Id, Ct));
        Assert.Equal([new ProductSpec("Operating weight", "1.7 t")], stored.Specs);
        Assert.Equal((ApiFactory.StartTime, world.Admin.Id), (stored.CreatedAt, stored.CreatedBy));
    }

    public static TheoryData<string, object, string> InvalidFields() => new()
    {
        { "empty SKU", new { sku = "" }, "sku" },
        { "lower-case SKU", new { sku = "exc-17" }, "sku" },
        { "double hyphen", new { sku = "EXC--17" }, "sku" },
        { "trailing hyphen", new { sku = "EXC-" }, "sku" },
        { "long SKU", new { sku = "EXCAVATOR-1234567-89" + "0" }, "sku" },
        { "empty name", new { name = " " }, "name" },
        { "long name", new { name = new string('n', 101) }, "name" },
        { "long description", new { description = new string('d', 2001) }, "description" },
        { "no category", new { categoryId = 0 }, "categoryId" },
        { "negative turnaround", new { turnaroundMinutes = -1 }, "turnaroundMinutes" },
        { "turnaround over a week", new { turnaroundMinutes = 10_081 }, "turnaroundMinutes" },
        { "service interval of zero", new { serviceIntervalDays = 0 }, "serviceIntervalDays" },
        { "service interval over two years", new { serviceIntervalDays = 731 }, "serviceIntervalDays" },
        { "service of no time", new { serviceMinutes = 0 }, "serviceMinutes" },
        { "service over a week", new { serviceMinutes = 10_081 }, "serviceMinutes" },
        { "empty spec name", new { specs = new[] { new { name = "", value = "1" } } }, "specs[0].name" },
        { "empty spec value", new { specs = new[] { new { name = "Weight", value = " " } } }, "specs[0].value" },
        { "long spec name", new { specs = new[] { new { name = new string('s', 51), value = "1" } } }, "specs[0].name" },
        { "long spec value", new { specs = new[] { new { name = "Weight", value = new string('v', 201) } } }, "specs[0].value" },
        {
            "repeated spec name",
            new { specs = new[] { new { name = "Weight", value = "1 t" }, new { name = "Width", value = "1 m" }, new { name = "WEIGHT ", value = "2 t" } } },
            "specs[2].name"
        },
        { "too many specs", new { specs = Enumerable.Range(1, 21).Select(i => new { name = $"Spec {i}", value = "1" }).ToArray() }, "specs" },
    };

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Invalid_product_fields_are_field_errors(string because, object change, string field)
    {
        var (_, c) = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/products", Merge(NewProduct(c.Excavators.Id), change));

        Assert.False(string.IsNullOrEmpty(because));
        await AssertFieldError(response, field);
    }

    [Fact]
    public async Task A_product_belongs_to_an_existing_subcategory()
    {
        var (_, c) = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        await AssertFieldError(await client.SendJsonAsync(HttpMethod.Post, "/api/products", NewProduct(c.Earthmoving.Id)), "categoryId");
        await AssertFieldError(await client.SendJsonAsync(HttpMethod.Post, "/api/products", NewProduct(999_999)), "categoryId");
    }

    [Fact]
    public async Task A_sku_that_is_already_used_is_a_field_error()
    {
        var (_, c) = await CatalogueAsync();
        await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator");
        var other = await Api.CreateProductAsync(c.Loaders, "LDR-1", "Compact loader");
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var created = await client.SendJsonAsync(HttpMethod.Post, "/api/products", NewProduct(c.Excavators.Id));
        var updated = await client.SendJsonAsync(
            HttpMethod.Put, $"/api/products/{other.Id}", Update(c.Loaders.Id, "EXC-17"), HttpTestExtensions.ETagOf(other.RowVersion));

        await AssertFieldError(created, "sku");
        await AssertFieldError(updated, "sku");
    }

    [Fact]
    public async Task An_admin_updates_a_product_including_its_sku_and_category()
    {
        var (world, c) = await CatalogueAsync();
        var product = await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator", specs: [new("Weight", "1.7 t")]);
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        Api.Time.Advance(TimeSpan.FromHours(1));

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/products/{product.Id}",
            Update(c.Loaders.Id, "LDR-17", isActive: false),
            HttpTestExtensions.ETagOf(product.RowVersion));

        var updated = await response.ReadOkJsonAsync<ProductResponse>();
        Assert.Equal(("LDR-17", c.Loaders.Id, "Loaders", false), (updated.Sku, updated.CategoryId, updated.CategoryName, updated.IsActive));
        Assert.Empty(updated.Specs);
        Assert.NotEqual(Convert.ToBase64String(product.RowVersion), updated.Version);
        Assert.Equal($"\"{updated.Version}\"", response.Headers.ETag?.ToString());
        var stored = await Api.QueryAsync(db => db.Set<Product>().SingleAsync(p => p.Id == product.Id, Ct));
        Assert.Equal((ApiFactory.StartTime.AddHours(1), world.Admin.Id), (stored.UpdatedAt, stored.UpdatedBy));
    }

    [Fact]
    public async Task An_update_needs_the_current_version()
    {
        var (_, c) = await CatalogueAsync();
        var product = await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator");
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/products/{product.Id}";
        var first = await client.SendJsonAsync(HttpMethod.Put, url, Update(c.Excavators.Id, "EXC-17"), HttpTestExtensions.ETagOf(product.RowVersion));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var stale = await client.SendJsonAsync(HttpMethod.Put, url, Update(c.Excavators.Id, "EXC-18"), HttpTestExtensions.ETagOf(product.RowVersion));
        var missing = await client.SendJsonAsync(HttpMethod.Put, url, Update(c.Excavators.Id, "EXC-18"));

        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        await AssertProblem(missing, (HttpStatusCode)428, "VERSION_REQUIRED");
        Assert.Equal("EXC-17", await Api.QueryAsync(db => db.Set<Product>().Where(p => p.Id == product.Id).Select(p => p.Sku).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Stock_counts_a_products_assets_per_branch_and_status()
    {
        var (world, c) = await CatalogueAsync();
        var mini = await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator");
        var other = await Api.CreateProductAsync(c.Excavators, "EXC-55", "Midi excavator");
        await Api.CreateAssetAsync(mini, world.Sydney, "EXC-0001");
        await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0002");
        await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0003");
        await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0004", AssetStatus.UnderRepair);
        await Api.CreateAssetAsync(mini, world.Sydney, "EXC-0005", AssetStatus.Retired);
        await Api.CreateAssetAsync(other, world.Hamilton, "EXC-0006");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var stock = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/products/{mini.Id}/stock")).ReadOkJsonAsync<List<BranchStock>>();
        var none = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/products/{(await Api.CreateProductAsync(c.Loaders, "LDR-1", "Loader")).Id}/stock"))
            .ReadOkJsonAsync<List<BranchStock>>();

        Assert.Equal(
            [
                new BranchStock(world.Auckland.Id, "AKL01", "Auckland", 2, 1, 0),
                new BranchStock(world.Sydney.Id, "SYD01", "Sydney", 1, 0, 1),
            ],
            stock);
        Assert.Empty(none);
    }

    [Fact]
    public async Task A_product_that_does_not_exist_is_404()
    {
        var (_, c) = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, "/api/products/999999"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, "/api/products/999999/stock"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(
            await client.SendJsonAsync(HttpMethod.Put, "/api/products/999999", Update(c.Excavators.Id, "EXC-17"), "\"AAAAAAAAB9E=\""),
            HttpStatusCode.NotFound,
            "NOT_FOUND");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(CatalogueRules.MaxTurnaroundMinutes + 1)]
    public async Task The_database_refuses_a_turnaround_out_of_range(int minutes)
    {
        var (_, c) = await CatalogueAsync();
        await Api.CreateProductAsync(c.Excavators, "EXC-7", "Longest turnaround", turnaroundMinutes: CatalogueRules.MaxTurnaroundMinutes);

        var error = await Assert.ThrowsAsync<DbUpdateException>(
            () => Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator", turnaroundMinutes: minutes));

        Assert.Contains("CK_Products_Turnaround", error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_service_schedule_is_saved_read_and_cleared_and_a_new_product_has_none()
    {
        var (_, c) = await CatalogueAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var created = await (await admin.SendJsonAsync(HttpMethod.Post, "/api/products", NewProduct(c.Excavators.Id)))
            .ReadOkJsonAsync<ProductResponse>(HttpStatusCode.Created);
        Assert.Equal((null, CatalogueRules.DefaultServiceMinutes), (created.ServiceIntervalDays, created.ServiceMinutes));

        var withSchedule = await (await admin.SendJsonAsync(
                HttpMethod.Put,
                $"/api/products/{created.Id}",
                new
                {
                    sku = "EXC-17", name = "Mini excavator", description = "", categoryId = c.Excavators.Id,
                    specs = Array.Empty<ProductSpec>(), turnaroundMinutes = 60, isActive = true,
                    serviceIntervalDays = 180, serviceMinutes = 240,
                },
                $"\"{created.Version}\""))
            .ReadOkJsonAsync<ProductResponse>();
        Assert.Equal((180, 240), (withSchedule.ServiceIntervalDays, withSchedule.ServiceMinutes));
        var read = await (await admin.SendJsonAsync(HttpMethod.Get, $"/api/products/{created.Id}")).ReadOkJsonAsync<ProductResponse>();
        Assert.Equal((180, 240), (read.ServiceIntervalDays, read.ServiceMinutes));

        var cleared = await (await admin.SendJsonAsync(
                HttpMethod.Put,
                $"/api/products/{created.Id}",
                new
                {
                    sku = "EXC-17", name = "Mini excavator", description = "", categoryId = c.Excavators.Id,
                    specs = Array.Empty<ProductSpec>(), turnaroundMinutes = 60, isActive = true, serviceMinutes = 240,
                },
                $"\"{withSchedule.Version}\""))
            .ReadOkJsonAsync<ProductResponse>();
        Assert.Equal((null, 240), (cleared.ServiceIntervalDays, cleared.ServiceMinutes));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(CatalogueRules.MaxServiceIntervalDays + 1, 60)]
    [InlineData(30, 0)]
    [InlineData(30, CatalogueRules.MaxServiceMinutes + 1)]
    public async Task The_database_refuses_a_service_schedule_out_of_range(int days, int minutes)
    {
        var (_, c) = await CatalogueAsync();

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(new Product
        {
            CategoryId = c.Excavators.Id,
            Sku = "EXC-17",
            Name = "Mini excavator",
            Slug = "mini-excavator",
            ServiceIntervalDays = days,
            ServiceMinutes = minutes,
        }));

        Assert.Contains("CK_Products_Service", error.InnerException?.Message, StringComparison.Ordinal);
    }

    internal sealed record Categories(Category Earthmoving, Category Excavators, Category Loaders, Category ScissorLifts);

    internal sealed record ProductRequest(
        string Sku, string Name, string Description, int CategoryId, ProductSpec[] Specs, int TurnaroundMinutes);

    internal static ProductRequest NewProduct(int categoryId) =>
        new("EXC-17", "Mini excavator", "A small excavator for tight sites.", categoryId, [], 60);

    internal static object Update(int categoryId, string sku, bool isActive = true) => new
    {
        sku,
        name = "Mini excavator",
        description = "",
        categoryId,
        specs = Array.Empty<ProductSpec>(),
        turnaroundMinutes = 30,
        isActive,
    };

    /// <summary>The world, plus Earthmoving (Excavators, Loaders) and Lifting (Scissor lifts).</summary>
    internal async Task<(World World, Categories Categories)> CatalogueAsync()
    {
        var world = await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var lifting = await Api.CreateCategoryAsync("Lifting", sortOrder: 1);
        return (world, new Categories(
            earthmoving,
            await Api.CreateCategoryAsync("Excavators", earthmoving),
            await Api.CreateCategoryAsync("Loaders", earthmoving, sortOrder: 1),
            await Api.CreateCategoryAsync("Scissor lifts", lifting)));
    }

    private static async Task<PagedResult<ProductSummary>> ListAsync(HttpClient client, string query) =>
        await (await client.SendJsonAsync(HttpMethod.Get, "/api/products" + query)).ReadOkJsonAsync<PagedResult<ProductSummary>>();

    private static List<string> Skus(PagedResult<ProductSummary> page) => [.. page.Items.Select(p => p.Sku)];

    /// <summary>The request with the fields of <paramref name="change"/> replaced.</summary>
    private static Dictionary<string, object?> Merge(ProductRequest request, object change)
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

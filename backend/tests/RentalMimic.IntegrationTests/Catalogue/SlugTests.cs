using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Branches;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Catalogue;

/// <summary>
/// The design's M11 slug rules on the back office's writes: a create request may leave the slug
/// out and gets one from the name, numbered while taken; a given slug that is taken or not valid
/// is a field error; admins change slugs, and an update that leaves the slug out keeps it.
/// </summary>
public sealed class SlugTests(ApiFactory api) : ApiTest(api)
{
    private static readonly string TooLong = new('a', 61);

    [Fact]
    public async Task A_category_without_a_slug_gets_one_from_its_name_numbered_while_taken()
    {
        var c = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var mini = await CreateCategoryAsync(client, new { name = "Mini Excavators", parentId = c.Earthmoving.Id });
        var second = await CreateCategoryAsync(client, new { name = "Excavators", parentId = c.Lifting.Id });
        var third = await CreateCategoryAsync(client, new { name = "  EXCAVATORS!  " });

        Assert.Equal("excavators", c.Excavators.Slug);
        Assert.Equal(["mini-excavators", "excavators-2", "excavators-3"], [mini.Slug, second.Slug, third.Slug]);
    }

    [Fact]
    public async Task A_category_slug_that_is_given_and_taken_or_not_valid_is_a_field_error()
    {
        var c = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var given = await CreateCategoryAsync(client, new { name = "Diggers", parentId = c.Earthmoving.Id, slug = "diggers-and-dozers" });
        foreach (var slug in new[] { "excavators", "lifting", "Diggers", "two  words", "-diggers", "diggers--2", TooLong })
        {
            await AssertFieldError(
                await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "Trenchers", slug }), "slug");
        }

        Assert.Equal("diggers-and-dozers", given.Slug);
        Assert.False(await Api.QueryAsync(db => db.Set<Category>().AnyAsync(x => x.Name == "Trenchers", Ct)));
    }

    [Fact]
    public async Task An_admin_changes_a_category_slug_and_an_update_without_one_keeps_it()
    {
        var c = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/categories/{c.Excavators.Id}";

        var changed = await (await client.SendJsonAsync(HttpMethod.Put, url, new { name = "Excavators", sortOrder = 0, slug = "diggers" }))
            .ReadOkJsonAsync<CategoryResponse>();
        var kept = await (await client.SendJsonAsync(HttpMethod.Put, url, new { name = "Big diggers", sortOrder = 0 }))
            .ReadOkJsonAsync<CategoryResponse>();
        var same = await client.SendJsonAsync(HttpMethod.Put, url, new { name = "Big diggers", sortOrder = 0, slug = "diggers" });
        var taken = await client.SendJsonAsync(HttpMethod.Put, url, new { name = "Big diggers", sortOrder = 0, slug = "loaders" });
        var invalid = await client.SendJsonAsync(HttpMethod.Put, url, new { name = "Big diggers", sortOrder = 0, slug = "Big diggers" });

        Assert.Equal("diggers", changed.Slug);
        Assert.Equal(("Big diggers", "diggers"), (kept.Name, kept.Slug));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        await AssertFieldError(taken, "slug");
        await AssertFieldError(invalid, "slug");
    }

    [Fact]
    public async Task A_product_without_a_slug_gets_one_from_its_name_and_a_taken_or_invalid_one_is_a_field_error()
    {
        var c = await CatalogueAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var first = await CreateProductAsync(client, NewProduct(c.Excavators.Id, "EXC-17", "1.7 t Mini Excavator"));
        var second = await CreateProductAsync(client, NewProduct(c.Excavators.Id, "EXC-18", "1.7 t mini excavator"));
        var given = await CreateProductAsync(client, NewProduct(c.Excavators.Id, "EXC-19", "Mini excavator", "small-digger"));
        foreach (var slug in new[] { "small-digger", "1-7-t-mini-excavator", "Small digger", "small_digger", TooLong })
        {
            await AssertFieldError(
                await client.SendJsonAsync(HttpMethod.Post, "/api/products", NewProduct(c.Excavators.Id, "EXC-20", "Other", slug)), "slug");
        }

        Assert.Equal(["1-7-t-mini-excavator", "1-7-t-mini-excavator-2", "small-digger"], [first.Slug, second.Slug, given.Slug]);
        Assert.False(await Api.QueryAsync(db => db.Set<Product>().AnyAsync(p => p.Sku == "EXC-20", Ct)));
    }

    [Fact]
    public async Task An_admin_changes_a_product_slug_and_an_update_without_one_keeps_it()
    {
        var c = await CatalogueAsync();
        var product = await Api.CreateProductAsync(c.Excavators, "EXC-17", "Mini excavator");
        var other = await Api.CreateProductAsync(c.Excavators, "EXC-18", "Big excavator");
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/products/{product.Id}";

        var changed = await (await client.SendJsonAsync(
                HttpMethod.Put, url, UpdateProduct(c.Excavators.Id, "small-digger"), HttpTestExtensions.ETagOf(product.RowVersion)))
            .ReadOkJsonAsync<ProductResponse>();
        var kept = await (await client.SendJsonAsync(HttpMethod.Put, url, UpdateProduct(c.Excavators.Id, null), $"\"{changed.Version}\""))
            .ReadOkJsonAsync<ProductResponse>();
        var taken = await client.SendJsonAsync(HttpMethod.Put, url, UpdateProduct(c.Excavators.Id, other.Slug), $"\"{kept.Version}\"");
        var invalid = await client.SendJsonAsync(HttpMethod.Put, url, UpdateProduct(c.Excavators.Id, "-small"), $"\"{kept.Version}\"");

        Assert.Equal(("mini-excavator", "big-excavator"), (product.Slug, other.Slug));
        Assert.Equal("small-digger", changed.Slug);
        Assert.Equal("small-digger", kept.Slug);
        await AssertFieldError(taken, "slug");
        await AssertFieldError(invalid, "slug");
    }

    [Fact]
    public async Task A_branch_without_a_slug_gets_one_from_its_name_and_a_taken_or_invalid_one_is_a_field_error()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var made = await CreateBranchAsync(client, Branch(world.North.Id, "WHG01", "Whangārei Central"));
        var numbered = await CreateBranchAsync(client, Branch(world.North.Id, "HAM02", "Hamilton"));
        var given = await CreateBranchAsync(client, Branch(world.North.Id, "TGA01", "Tauranga", "bay-of-plenty"));
        foreach (var slug in new[] { "auckland", "bay-of-plenty", "Bay of Plenty", TooLong })
        {
            await AssertFieldError(
                await client.SendJsonAsync(HttpMethod.Post, "/api/branches", Branch(world.North.Id, "NPL01", "New Plymouth", slug)), "slug");
        }

        Assert.Equal(["whangarei-central", "hamilton-2", "bay-of-plenty"], [made.Slug, numbered.Slug, given.Slug]);
        Assert.False(await Api.QueryAsync(db => db.Set<Branch>().AnyAsync(b => b.Code == "NPL01", Ct)));
    }

    [Fact]
    public async Task An_admin_changes_a_branch_slug_and_an_update_without_one_keeps_it()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/branches/{world.Hamilton.Id}";

        var changed = await (await client.SendJsonAsync(
                HttpMethod.Put, url, UpdateBranch(world.North.Id, "waikato"), HttpTestExtensions.ETagOf(world.Hamilton.RowVersion)))
            .ReadOkJsonAsync<BranchResponse>();
        var kept = await (await client.SendJsonAsync(HttpMethod.Put, url, UpdateBranch(world.North.Id, null), $"\"{changed.Version}\""))
            .ReadOkJsonAsync<BranchResponse>();
        var taken = await client.SendJsonAsync(HttpMethod.Put, url, UpdateBranch(world.North.Id, "auckland"), $"\"{kept.Version}\"");
        var invalid = await client.SendJsonAsync(HttpMethod.Put, url, UpdateBranch(world.North.Id, "waikato-"), $"\"{kept.Version}\"");

        Assert.Equal("hamilton", world.Hamilton.Slug);
        Assert.Equal(("waikato", "waikato"), (changed.Slug, kept.Slug));
        await AssertFieldError(taken, "slug");
        await AssertFieldError(invalid, "slug");
    }

    private sealed record Catalogue(Category Earthmoving, Category Excavators, Category Loaders, Category Lifting);

    /// <summary>The world, plus Earthmoving (Excavators, Loaders) and Lifting.</summary>
    private async Task<Catalogue> CatalogueAsync()
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var lifting = await Api.CreateCategoryAsync("Lifting", sortOrder: 1);
        return new Catalogue(
            earthmoving,
            await Api.CreateCategoryAsync("Excavators", earthmoving),
            await Api.CreateCategoryAsync("Loaders", earthmoving, sortOrder: 1),
            lifting);
    }

    private static async Task<CategoryResponse> CreateCategoryAsync(HttpClient client, object body) =>
        await (await client.SendJsonAsync(HttpMethod.Post, "/api/categories", body)).ReadOkJsonAsync<CategoryResponse>(HttpStatusCode.Created);

    private static async Task<ProductResponse> CreateProductAsync(HttpClient client, object body) =>
        await (await client.SendJsonAsync(HttpMethod.Post, "/api/products", body)).ReadOkJsonAsync<ProductResponse>(HttpStatusCode.Created);

    private static async Task<BranchResponse> CreateBranchAsync(HttpClient client, object body) =>
        await (await client.SendJsonAsync(HttpMethod.Post, "/api/branches", body)).ReadOkJsonAsync<BranchResponse>(HttpStatusCode.Created);

    private static object NewProduct(int categoryId, string sku, string name, string? slug = null) => new
    {
        sku,
        name,
        description = "",
        categoryId,
        specs = Array.Empty<ProductSpec>(),
        turnaroundMinutes = 60,
        slug,
    };

    private static object UpdateProduct(int categoryId, string? slug) => new
    {
        sku = "EXC-17",
        name = "Mini excavator",
        description = "",
        categoryId,
        specs = Array.Empty<ProductSpec>(),
        turnaroundMinutes = 60,
        isActive = true,
        slug,
    };

    private static Dictionary<string, object?> Branch(int regionId, string code, string name, string? slug = null)
    {
        var body = BranchTests.NewBranch(regionId).ToDictionary(p => p.Key, p => (object?)p.Value);
        body["code"] = code;
        body["name"] = name;
        body["slug"] = slug;
        return body;
    }

    private static object UpdateBranch(int regionId, string? slug) => new
    {
        name = "Hamilton",
        regionId,
        timeZoneId = "Pacific/Auckland",
        addressLine = "1 Test Street",
        city = "Hamilton",
        postcode = "3204",
        phone = "07 000 0000",
        isActive = true,
        slug,
    };
}

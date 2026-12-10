using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M11 public catalogue: anonymous reads of the categories and the active products,
/// in public types of their own.
/// </summary>
public sealed class PublicCatalogueTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task The_tree_holds_only_categories_with_an_active_product_in_order_with_counts()
    {
        await ShopAsync();
        using var client = CreateClient();

        var tree = await (await client.SendJsonAsync(HttpMethod.Get, "/api/public/categories"))
            .ReadOkJsonAsync<List<PublicCategory>>();

        var earthmoving = Assert.Single(tree);
        Assert.Equal(("earthmoving", "Earthmoving", 3), (earthmoving.Slug, earthmoving.Name, earthmoving.ProductCount));
        Assert.Equal(
            [new PublicSubcategory("excavators", "Excavators", 2), new PublicSubcategory("loaders", "Loaders", 1)],
            earthmoving.Children);
    }

    [Fact]
    public async Task Products_are_the_active_ones_in_name_order_and_a_top_level_category_includes_its_subcategories()
    {
        await ShopAsync();
        using var client = CreateClient();

        Assert.Equal(["Big excavator", "Compact loader", "Mini excavator"], await NamesAsync(client, ""));
        Assert.Equal(["Big excavator", "Compact loader", "Mini excavator"], await NamesAsync(client, "?category=earthmoving"));
        Assert.Equal(["Big excavator", "Mini excavator"], await NamesAsync(client, "?category=excavators"));
        Assert.Empty(await NamesAsync(client, "?category=lifting"));
        Assert.Empty(await NamesAsync(client, "?category=no-such-category"));
    }

    [Fact]
    public async Task A_search_matches_the_name_or_the_description_of_active_products()
    {
        await ShopAsync();
        using var client = CreateClient();

        Assert.Equal(["Big excavator", "Mini excavator"], await NamesAsync(client, "?q=EXCAVATOR"));
        Assert.Equal(["Compact loader"], await NamesAsync(client, "?q=bucket"));
        Assert.Equal(["Mini excavator"], await NamesAsync(client, "?category=excavators&q=mini"));
        Assert.Empty(await NamesAsync(client, "?q=old"));
    }

    [Fact]
    public async Task A_search_ranks_a_name_that_starts_with_it_then_one_that_contains_it_then_a_description()
    {
        var tools = await Api.CreateCategoryAsync("Tools");
        await Api.CreateProductAsync(tools, "T-1", "Chain saw");
        await Api.CreateProductAsync(tools, "T-2", "Saw bench");
        var cutter = await Api.CreateProductAsync(tools, "T-3", "Abrasive cutter");
        await Api.CreateProductAsync(tools, "T-4", "Bandsaw");
        await Api.CreateProductAsync(tools, "T-5", "Saw horse");
        await Api.QueryAsync(db => db.Set<Product>().Where(p => p.Id == cutter.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Description, "Cuts like a saw."), Ct));
        using var client = CreateClient();

        Assert.Equal(["Saw bench", "Saw horse", "Bandsaw", "Chain saw", "Abrasive cutter"], await NamesAsync(client, "?q=saw"));
    }

    [Fact]
    public async Task A_search_takes_percent_sign_underscore_and_bracket_as_themselves()
    {
        var tools = await Api.CreateCategoryAsync("Tools");
        await Api.CreateProductAsync(tools, "T-1", "50% off tool");
        await Api.CreateProductAsync(tools, "T-2", "Plain drill");
        await Api.CreateProductAsync(tools, "T-3", "Tool_kit [big]");
        using var client = CreateClient();

        Assert.Equal(["50% off tool"], await NamesAsync(client, "?q=%25"));
        Assert.Equal(["Tool_kit [big]"], await NamesAsync(client, "?q=_"));
        Assert.Equal(["Tool_kit [big]"], await NamesAsync(client, "?q=%5Bbig%5D"));
        Assert.Empty(await NamesAsync(client, "?q=%5Ba-z%5D"));
    }

    [Fact]
    public async Task A_search_longer_than_eighty_characters_is_cut_off_and_still_answers()
    {
        var tools = await Api.CreateCategoryAsync("Tools");
        await Api.CreateProductAsync(tools, "T-1", "Plain drill");
        using var client = CreateClient();

        var tooLong = "plain drill".PadRight(80, ' ') + "zzzz";
        Assert.Equal(["Plain drill"], await NamesAsync(client, "?q=" + Uri.EscapeDataString(tooLong)));
        Assert.Empty(await NamesAsync(client, "?q=" + new string('x', 200)));
    }

    [Fact]
    public async Task Products_come_a_page_at_a_time()
    {
        await ShopAsync();
        using var client = CreateClient();

        var page = await (await client.SendJsonAsync(HttpMethod.Get, "/api/public/products?page=2&pageSize=2"))
            .ReadOkJsonAsync<PagedResult<PublicProductSummary>>();

        Assert.Equal((2, 2, 3), (page.Page, page.PageSize, page.Total));
        var mini = Assert.Single(page.Items);
        Assert.Equal(
            new PublicProductSummary(
                "mini-excavator",
                "Mini excavator",
                "A made-up mini excavator.",
                new PublicCategoryLink("excavators", "Excavators"),
                new PublicImage(_miniFront!, 640, 480, "The mini excavator from the front.")),
            mini);
    }

    [Fact]
    public async Task A_product_is_read_by_its_slug_with_its_categories_and_specifications()
    {
        await ShopAsync();
        using var client = CreateClient();

        var product = await (await client.SendJsonAsync(HttpMethod.Get, "/api/public/products/mini-excavator"))
            .ReadOkJsonAsync<PublicProduct>();

        Assert.Equal(("mini-excavator", "Mini excavator", "A made-up mini excavator."), (product.Slug, product.Name, product.Description));
        Assert.Equal(new PublicCategoryLink("excavators", "Excavators"), product.Category);
        Assert.Equal(new PublicCategoryLink("earthmoving", "Earthmoving"), product.TopCategory);
        Assert.Equal([new PublicSpec("Operating weight", "1.7 t"), new PublicSpec("Dig depth", "2.2 m")], product.Specs);
        Assert.Equal(
            [
                new PublicImage(_miniFront!, 640, 480, "The mini excavator from the front."),
                new PublicImage(_miniSide!, 800, 600, "The mini excavator from the side."),
            ],
            product.Images);
    }

    [Fact]
    public async Task A_product_without_pictures_has_no_main_picture()
    {
        await ShopAsync();
        using var client = CreateClient();

        var page = await (await client.SendJsonAsync(HttpMethod.Get, "/api/public/products?category=loaders"))
            .ReadOkJsonAsync<PagedResult<PublicProductSummary>>();

        Assert.Null(Assert.Single(page.Items).Image);
    }

    [Theory]
    [InlineData("old-excavator")]
    [InlineData("no-such-product")]
    public async Task A_product_that_is_not_active_or_not_there_is_not_found(string slug)
    {
        await ShopAsync();
        using var client = CreateClient();

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, $"/api/public/products/{slug}"), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Public_responses_carry_only_the_fields_a_visitor_may_see()
    {
        await ShopAsync();
        using var client = CreateClient();

        Assert.Equal(
            ["[].children", "[].children[].name", "[].children[].productCount", "[].children[].slug", "[].name", "[].productCount", "[].slug"],
            await client.FieldsAsync("/api/public/categories"));
        Assert.Equal(
            [
                "items", "items[].category", "items[].category.name", "items[].category.slug", "items[].description",
                "items[].image", "items[].image.altText", "items[].image.height", "items[].image.url", "items[].image.width",
                "items[].name", "items[].slug", "page", "pageSize", "total",
            ],
            await client.FieldsAsync("/api/public/products"));
        Assert.Equal(
            [
                "category", "category.name", "category.slug", "description",
                "images", "images[].altText", "images[].height", "images[].url", "images[].width",
                "name", "slug", "specs", "specs[].name", "specs[].value", "topCategory", "topCategory.name", "topCategory.slug",
            ],
            await client.FieldsAsync("/api/public/products/mini-excavator"));
    }

    [Theory]
    [InlineData("POST", "/api/public/categories")]
    [InlineData("PUT", "/api/public/products/mini-excavator")]
    [InlineData("DELETE", "/api/public/products/mini-excavator")]
    public async Task The_public_api_only_reads(string method, string path)
    {
        await Api.CreateWorldAsync();
        await ShopAsync();
        using var anonymous = CreateClient();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var body = method == "DELETE" ? null : new { };

        // Only the GET endpoints are open; another method finds none, so it needs sign-in first.
        await AssertProblem(await anonymous.SendJsonAsync(new HttpMethod(method), path, body), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        await AssertProblem(await admin.SendJsonAsync(new HttpMethod(method), path, body), HttpStatusCode.MethodNotAllowed, "METHOD_NOT_ALLOWED");
    }

    private string? _miniFront;
    private string? _miniSide;

    /// <summary>
    /// Earthmoving: Excavators (Mini and Big excavators, and an inactive old one) and Loaders
    /// (Compact loader). Lifting holds only an inactive product; Power holds none. The mini
    /// excavator has two pictures, the front one first.
    /// </summary>
    private async Task ShopAsync()
    {
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var lifting = await Api.CreateCategoryAsync("Lifting", sortOrder: 1);
        var power = await Api.CreateCategoryAsync("Power", sortOrder: 2);
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        var loaders = await Api.CreateCategoryAsync("Loaders", earthmoving, sortOrder: 1);
        var scissorLifts = await Api.CreateCategoryAsync("Scissor lifts", lifting);
        await Api.CreateCategoryAsync("Generators", power);

        var mini = await Api.CreateProductAsync(
            excavators, "EXC-17", "Mini excavator", specs: [new ProductSpec("Operating weight", "1.7 t"), new ProductSpec("Dig depth", "2.2 m")]);
        var side = await Api.CreateImageAsync(mini, "The mini excavator from the side.", sortOrder: 1, bytes: TestImages.Png(800, 600));
        var front = await Api.CreateImageAsync(mini, "The mini excavator from the front.", sortOrder: 0, bytes: TestImages.Jpeg());
        _miniFront = ProductImageEndpoints.ImageUrlPrefix + front.Key;
        _miniSide = ProductImageEndpoints.ImageUrlPrefix + side.Key;
        await Api.CreateProductAsync(excavators, "EXC-50", "Big excavator");
        await Api.CreateProductAsync(excavators, "EXC-01", "Old excavator", isActive: false);
        var loader = await Api.CreateProductAsync(loaders, "LDR-1", "Compact loader");
        await Api.QueryAsync(db => db.Set<Product>().Where(p => p.Id == loader.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Description, "A made-up loader with a four-in-one bucket."), Ct));
        await Api.CreateProductAsync(scissorLifts, "SL-19", "Scissor lift", isActive: false);
    }

    private static async Task<List<string>> NamesAsync(HttpClient client, string query) =>
        (await (await client.SendJsonAsync(HttpMethod.Get, "/api/public/products" + query))
            .ReadOkJsonAsync<PagedResult<PublicProductSummary>>())
        .Items.Select(p => p.Name).ToList();
}

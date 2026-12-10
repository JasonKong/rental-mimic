using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Catalogue;

/// <summary>
/// Every role against every catalogue write, aimed at Auckland's stock. The catalogue itself is
/// the admin's; region managers change the status of assets in their region. Reads are open to
/// every signed-in user.
/// </summary>
public sealed class CatalogueAuthorizationTests(ApiFactory api) : ApiTest(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Writes =
    [
        //                                Admin OwnMgr OtherMgr Staff Anon
        ("POST /categories",               [201, 403, 403, 403, 401]),
        ("PUT /categories/earthmoving",    [200, 403, 403, 403, 401]),
        ("DELETE /categories/empty",       [204, 403, 403, 403, 401]),
        ("POST /products",                 [201, 403, 403, 403, 401]),
        ("PUT /products/mini",             [200, 403, 403, 403, 401]),
        ("POST /assets",                   [201, 403, 403, 403, 401]),
        ("PUT /assets/auckland",           [200, 403, 403, 403, 401]),
        ("POST /assets/auckland/status",   [200, 200, 403, 403, 401]),
    ];

    private static readonly string[] Reads =
    [
        "/api/categories",
        "/api/categories/{excavators}",
        "/api/products",
        "/api/products/{mini}",
        "/api/products/{mini}/stock",
        "/api/assets",
        "/api/assets/{auckland}",
        "/api/assets/{auckland}/status-changes",
    ];

    public static TheoryData<string, Actor, int> WriteCases() => MatrixAssert.Cases(Writes);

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
    public async Task Each_role_may_change_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        var world = await Api.CreateWorldAsync();
        var stock = await CreateStockAsync(world);
        using var client = await ClientForAsync(actor);

        var response = endpoint switch
        {
            "POST /categories" => await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "Lifting" }),
            "PUT /categories/earthmoving" => await client.SendJsonAsync(
                HttpMethod.Put, $"/api/categories/{stock.Earthmoving.Id}", new { name = "Earthworks", sortOrder = 0 }),
            "DELETE /categories/empty" => await client.SendJsonAsync(HttpMethod.Delete, $"/api/categories/{stock.Empty.Id}"),
            "POST /products" => await client.SendJsonAsync(
                HttpMethod.Post, "/api/products", ProductTests.NewProduct(stock.Excavators.Id) with { Sku = "EXC-99" }),
            "PUT /products/mini" => await client.SendJsonAsync(
                HttpMethod.Put,
                $"/api/products/{stock.Mini.Id}",
                ProductTests.Update(stock.Excavators.Id, "EXC-18"),
                HttpTestExtensions.ETagOf(stock.Mini.RowVersion)),
            "POST /assets" => await client.SendJsonAsync(
                HttpMethod.Post, "/api/assets", AssetTests.NewAsset(stock.Mini.Id, world.Auckland.Id)),
            "PUT /assets/auckland" => await client.SendJsonAsync(
                HttpMethod.Put,
                $"/api/assets/{stock.AucklandAsset.Id}",
                new { serialNumber = "SN-2", acquiredOn = "2026-01-01" },
                HttpTestExtensions.ETagOf(stock.AucklandAsset.RowVersion)),
            "POST /assets/auckland/status" => await client.SendJsonAsync(
                HttpMethod.Post,
                $"/api/assets/{stock.AucklandAsset.Id}/status",
                new { status = "Retired", reason = "Written off" },
                HttpTestExtensions.ETagOf(stock.AucklandAsset.RowVersion)),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }

    [Theory]
    [MemberData(nameof(ReadCases))]
    public async Task Every_signed_in_user_may_read_the_catalogue_and_nobody_else(string path, Actor actor, int expected)
    {
        var world = await Api.CreateWorldAsync();
        var stock = await CreateStockAsync(world);
        using var client = await ClientForAsync(actor);
        var url = path
            .Replace("{excavators}", Id(stock.Excavators.Id), StringComparison.Ordinal)
            .Replace("{mini}", Id(stock.Mini.Id), StringComparison.Ordinal)
            .Replace("{auckland}", Id(stock.AucklandAsset.Id), StringComparison.Ordinal);

        var response = await client.SendJsonAsync(HttpMethod.Get, url);

        await MatrixAssert.StatusAsync(response, expected);
    }

    private static string Id(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Stock(Category Earthmoving, Category Excavators, Category Empty, Product Mini, Asset AucklandAsset);

    private async Task<Stock> CreateStockAsync(World world)
    {
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        var empty = await Api.CreateCategoryAsync("Empty", earthmoving, sortOrder: 1);
        var mini = await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator");
        var asset = await Api.CreateAssetAsync(mini, world.Auckland, "EXC-0001");
        return new Stock(earthmoving, excavators, empty, mini, asset);
    }
}

using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Storage;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Catalogue;

/// <summary>
/// The design's M11 product images: admins upload PNG, JPEG and WebP pictures (at most eight a
/// product, 2 MB each, bytes of the type they claim), describe, order and delete them; a file is
/// deleted with the last row that uses it; anyone reads the bytes, cached for a year.
/// </summary>
public sealed class ProductImageTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task An_admin_uploads_PNG_JPEG_and_WebP_pictures_after_the_others()
    {
        var product = await ProductAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var png = await (await UploadAsync(admin, product.Id, TestImages.Png(640, 480), "image/png", "  The front.  "))
            .ReadOkJsonAsync<ProductImageResponse>(HttpStatusCode.Created);
        var jpeg = await (await UploadAsync(admin, product.Id, TestImages.Jpeg(1024, 768), "image/jpeg", "The side."))
            .ReadOkJsonAsync<ProductImageResponse>(HttpStatusCode.Created);
        var webp = await (await UploadAsync(admin, product.Id, TestImages.WebP(300, 200), "image/webp", "The back."))
            .ReadOkJsonAsync<ProductImageResponse>(HttpStatusCode.Created);

        Assert.Equal(("image/png", 640, 480, "The front.", 0), (png.ContentType, png.Width, png.Height, png.AltText, png.SortOrder));
        Assert.Equal(("image/jpeg", 1024, 768, 1), (jpeg.ContentType, jpeg.Width, jpeg.Height, jpeg.SortOrder));
        Assert.Equal(("image/webp", 300, 200, 2), (webp.ContentType, webp.Width, webp.Height, webp.SortOrder));
        Assert.Equal(TestImages.Png(640, 480).Length, png.ByteSize);
        Assert.Matches("^/api/public/images/[0-9a-f]{64}\\.png$", png.Url);
        Assert.True(Api.Images.Contains(png.Url[ProductImageEndpoints.ImageUrlPrefix.Length..]));

        var read = await (await admin.SendJsonAsync(HttpMethod.Get, $"/api/products/{product.Id}")).ReadOkJsonAsync<ProductResponse>();
        Assert.Equal([png, jpeg, webp], read.Images);
    }

    public static TheoryData<string, string> Mismatches() => new()
    {
        { "png-as-jpeg", "image/jpeg" },
        { "jpeg-as-png", "image/png" },
        { "webp-as-png", "image/png" },
        { "text", "image/png" },
        { "empty", "image/webp" },
        { "zero-size", "image/png" },
    };

    [Theory]
    [MemberData(nameof(Mismatches))]
    public async Task An_upload_whose_bytes_are_not_an_image_of_the_type_it_says_is_a_field_error(string file, string contentType)
    {
        var product = await ProductAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var bytes = file switch
        {
            "png-as-jpeg" => TestImages.Png(),
            "jpeg-as-png" => TestImages.Jpeg(),
            "webp-as-png" => TestImages.WebP(),
            "text" => "not a picture"u8.ToArray(),
            "zero-size" => TestImages.Png(0, 480),
            _ => [],
        };

        await AssertFieldError(await UploadAsync(admin, product.Id, bytes, contentType), "image");
        Assert.False(await Api.QueryAsync(db => db.Set<ProductImage>().AnyAsync(Ct)));
    }

    [Fact]
    public async Task An_upload_over_2_MB_or_over_8000_pixels_a_side_is_a_field_error()
    {
        var product = await ProductAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        byte[] tooBig = [.. TestImages.Png(), .. new byte[CatalogueRules.MaxImageBytes]];
        byte[] justFits = [.. TestImages.Png(), .. new byte[CatalogueRules.MaxImageBytes - TestImages.Png().Length]];

        await AssertFieldError(await UploadAsync(admin, product.Id, tooBig, "image/png"), "image");
        await AssertFieldError(await UploadAsync(admin, product.Id, TestImages.Png(8001, 100), "image/png"), "image");
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(admin, product.Id, justFits, "image/png")).StatusCode);
    }

    [Fact]
    public async Task A_product_has_at_most_eight_pictures()
    {
        var product = await ProductAsync();
        for (var i = 0; i < CatalogueRules.MaxImagesPerProduct; i++)
        {
            await Api.CreateImageAsync(product, $"Picture {i}.", sortOrder: i);
        }

        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        await AssertFieldError(await UploadAsync(admin, product.Id, TestImages.Png(salt: "ninth"), "image/png"), "image");
    }

    [Fact]
    public async Task Alt_text_is_required_and_at_most_200_characters()
    {
        var product = await ProductAsync();
        var image = await Api.CreateImageAsync(product, "The front.");
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        await AssertFieldError(await UploadAsync(admin, product.Id, TestImages.Png(), "image/png", alt: null), "alt");
        await AssertFieldError(await UploadAsync(admin, product.Id, TestImages.Png(), "image/png", alt: "   "), "alt");
        await AssertFieldError(await UploadAsync(admin, product.Id, TestImages.Png(), "image/png", alt: new string('a', 201)), "alt");
        await AssertFieldError(
            await admin.SendJsonAsync(HttpMethod.Put, $"/api/products/{product.Id}/images/{image.Id}", new { altText = " " }), "altText");

        var changed = await (await admin.SendJsonAsync(
                HttpMethod.Put, $"/api/products/{product.Id}/images/{image.Id}", new { altText = "The front, bucket down." }))
            .ReadOkJsonAsync<ProductImageResponse>();
        Assert.Equal("The front, bucket down.", changed.AltText);
    }

    [Fact]
    public async Task An_admin_orders_the_pictures_listing_each_once()
    {
        var product = await ProductAsync();
        var first = await Api.CreateImageAsync(product, "First.", sortOrder: 0);
        var second = await Api.CreateImageAsync(product, "Second.", sortOrder: 1);
        var third = await Api.CreateImageAsync(product, "Third.", sortOrder: 2);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/products/{product.Id}/images/order";

        var ordered = await (await admin.SendJsonAsync(HttpMethod.Put, url, new { imageIds = new[] { third.Id, first.Id, second.Id } }))
            .ReadOkJsonAsync<List<ProductImageResponse>>();

        Assert.Equal([("Third.", 0), ("First.", 1), ("Second.", 2)], ordered.Select(i => (i.AltText, i.SortOrder)));
        await AssertFieldError(await admin.SendJsonAsync(HttpMethod.Put, url, new { imageIds = new[] { third.Id, first.Id } }), "imageIds");
        await AssertFieldError(await admin.SendJsonAsync(HttpMethod.Put, url, new { imageIds = new[] { third.Id, first.Id, first.Id } }), "imageIds");
        await AssertFieldError(await admin.SendJsonAsync(HttpMethod.Put, url, new { imageIds = new[] { third.Id, first.Id, 999_999 } }), "imageIds");
    }

    [Fact]
    public async Task Deleting_a_picture_renumbers_the_others_and_its_file_goes_with_the_last_row_that_uses_it()
    {
        var product = await ProductAsync();
        var other = await Api.CreateProductAsync(product.Category ?? await Api.QueryAsync(db => db.Set<Category>().FirstAsync(c => c.ParentId != null, Ct)), "EXC-18", "Midi excavator");
        var shared = TestImages.Png(salt: "shared");
        var first = await Api.CreateImageAsync(product, "First.", sortOrder: 0, bytes: shared);
        var second = await Api.CreateImageAsync(product, "Second.", sortOrder: 1);
        var elsewhere = await Api.CreateImageAsync(other, "The same picture.", sortOrder: 0, bytes: shared);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var deleted = await admin.SendJsonAsync(HttpMethod.Delete, $"/api/products/{product.Id}/images/{first.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<ProductImage>().Where(i => i.Id == second.Id).Select(i => i.SortOrder).SingleAsync(Ct)));
        Assert.True(Api.Images.Contains(first.Key));

        await admin.SendJsonAsync(HttpMethod.Delete, $"/api/products/{other.Id}/images/{elsewhere.Id}");

        Assert.False(Api.Images.Contains(first.Key));
        Assert.True(Api.Images.Contains(second.Key));
        await AssertProblem(
            await admin.SendJsonAsync(HttpMethod.Delete, $"/api/products/{other.Id}/images/{second.Id}"), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Only_admins_manage_pictures()
    {
        await Api.CreateWorldAsync();
        var product = await ProductAsync(world: false);
        var image = await Api.CreateImageAsync(product, "The front.");
        using var anonymous = CreateClient();
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);

        foreach (var (client, status, code) in new[]
        {
            (anonymous, HttpStatusCode.Unauthorized, "UNAUTHENTICATED"),
            (manager, HttpStatusCode.Forbidden, "FORBIDDEN"),
        })
        {
            await AssertProblem(await UploadAsync(client, product.Id, TestImages.Png(salt: "new"), "image/png"), status, code);
            await AssertProblem(
                await client.SendJsonAsync(HttpMethod.Put, $"/api/products/{product.Id}/images/{image.Id}", new { altText = "Mine." }), status, code);
            await AssertProblem(
                await client.SendJsonAsync(HttpMethod.Put, $"/api/products/{product.Id}/images/order", new { imageIds = new[] { image.Id } }), status, code);
            await AssertProblem(await client.SendJsonAsync(HttpMethod.Delete, $"/api/products/{product.Id}/images/{image.Id}"), status, code);
        }

        Assert.Equal("The front.", await Api.QueryAsync(db => db.Set<ProductImage>().Select(i => i.AltText).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Only_the_upload_takes_an_image_body_and_it_takes_no_other_type()
    {
        var product = await ProductAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var text = await UploadAsync(admin, product.Id, "not a picture"u8.ToArray(), "text/plain");
        var json = await UploadAsync(admin, product.Id, TestImages.Png(), "application/json");
        var gif = await UploadAsync(admin, product.Id, [.. "GIF89a"u8, 1, 0, 1, 0], "image/gif");
        using var elsewhere = new ByteArrayContent(TestImages.Png());
        elsewhere.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        var imageToProduct = await admin.PutAsync(new Uri($"/api/products/{product.Id}", UriKind.Relative), elsewhere, Ct);

        await AssertProblem(text, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
        await AssertProblem(json, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
        await AssertProblem(gif, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
        await AssertProblem(imageToProduct, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
    }

    [Fact]
    public async Task Anyone_reads_a_pictures_bytes_cached_for_a_year()
    {
        var product = await ProductAsync();
        var bytes = TestImages.Jpeg(salt: "public");
        var image = await Api.CreateImageAsync(product, "The front.", bytes: bytes);
        using var anonymous = CreateClient();

        var response = await anonymous.GetAsync(new Uri(ProductImageEndpoints.ImageUrlPrefix + image.Key, UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=31536000, immutable", response.Headers.CacheControl?.ToString());
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000.png")]
    [InlineData("not-a-key.png")]
    [InlineData("..%2F..%2Fappsettings.json")]
    public async Task A_key_no_picture_uses_is_not_found(string key)
    {
        await ProductAsync();
        using var anonymous = CreateClient();

        var response = await anonymous.GetAsync(new Uri(ProductImageEndpoints.ImageUrlPrefix + key, UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<Product> ProductAsync(bool world = true)
    {
        if (world)
        {
            await Api.CreateWorldAsync();
        }

        var excavators = await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving"));
        var product = await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator");
        product.Category = excavators;
        return product;
    }

    private static async Task<HttpResponseMessage> UploadAsync(
        HttpClient client, int productId, byte[] bytes, string contentType, string? alt = "A picture.")
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        var url = $"/api/products/{productId}/images" + (alt is null ? "" : "?alt=" + Uri.EscapeDataString(alt));
        var response = await client.PostAsync(new Uri(url, UriKind.Relative), content, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }
}

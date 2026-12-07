using System.ComponentModel;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Storage;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>A product's picture. <c>Url</c> serves its bytes; the first by <c>SortOrder</c> is the main picture.</summary>
public sealed record ProductImageResponse(
    int Id, string Url, string ContentType, int Width, int Height, int ByteSize, string AltText, int SortOrder);

public sealed record UpdateProductImageRequest(string AltText);

/// <summary>Every one of the product's images, once, in the order they are to be shown.</summary>
public sealed record OrderProductImagesRequest(IReadOnlyList<int> ImageIds);

public sealed class UpdateProductImageRequestValidator : AbstractValidator<UpdateProductImageRequest>
{
    public UpdateProductImageRequestValidator() => RuleFor(r => r.AltText).ValidAltText();
}

internal static class ProductImageRules
{
    public const string DescribeIt = "Say what the picture shows, for people who cannot see it.";

    public static IRuleBuilderOptions<T, string> ValidAltText<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(text => !string.IsNullOrWhiteSpace(text)).WithMessage(DescribeIt)
            .MaximumLength(CatalogueRules.MaxAltTextLength).WithMessage($"Use at most {CatalogueRules.MaxAltTextLength} characters.");
}

/// <summary>
/// A product's pictures (M11), for admins. An upload's body is the image itself, so the JSON-only
/// rule lets the three image types through to that one endpoint (<see cref="AcceptsImageBody"/>).
/// </summary>
public static class ProductImageEndpoints
{
    public const string ImageUrlPrefix = "/api/public/images/";

    public static RouteGroupBuilder MapProductImages(this RouteGroupBuilder api)
    {
        var images = api.MapGroup("/products/{id:int}/images")
            .WithTags("Catalogue")
            .RequireAuthorization(Policies.Admin)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        images.MapPost("", UploadAsync)
            .WithName("UploadProductImage")
            .WithMetadata(new AcceptsImageBody())
            .Accepts<Stream>(ImageHeader.Png, ImageHeader.Jpeg, ImageHeader.WebP)
            .ProducesValidationProblem();
        images.MapPut("/{imageId:int}", UpdateAsync)
            .WithName("UpdateProductImage")
            .WithValidation<UpdateProductImageRequest>();
        images.MapPut("/order", OrderAsync)
            .WithName("OrderProductImages")
            .ProducesValidationProblem();
        images.MapDelete("/{imageId:int}", DeleteAsync).WithName("DeleteProductImage");

        return api;
    }

    /// <summary>
    /// Adds a picture after the product's others. The body is the image: PNG, JPEG or WebP, at
    /// most 2 MB, whose bytes must be of the type the request says. A product has at most eight.
    /// </summary>
    private static async Task<Results<Created<ProductImageResponse>, ValidationProblem, ProblemHttpResult>> UploadAsync(
        int id,
        [Description("What the picture shows, for people who cannot see it.")] string? alt,
        HttpRequest request,
        AppDbContext db,
        IImageStore store,
        CancellationToken ct)
    {
        if (!await db.Products().AnyAsync(p => p.Id == id, ct))
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(alt))
        {
            return ApiProblem.Validation("alt", ProductImageRules.DescribeIt);
        }

        if (alt.Trim().Length > CatalogueRules.MaxAltTextLength)
        {
            return ApiProblem.Validation("alt", $"Use at most {CatalogueRules.MaxAltTextLength} characters.");
        }

        var count = await db.ProductImages().CountAsync(i => i.ProductId == id, ct);
        if (count >= CatalogueRules.MaxImagesPerProduct)
        {
            return ApiProblem.Validation("image", $"A product has at most {CatalogueRules.MaxImagesPerProduct} pictures. Delete one first.");
        }

        var contentType = MediaTypeHeaderValue.TryParse(request.ContentType, out var media) ? media.MediaType.Value : null;
        if (contentType is null || !ImageHeader.Extensions.ContainsKey(contentType))
        {
            return ApiProblem.Validation("image", "Send a PNG, JPEG or WebP image.");
        }

        var bytes = await ReadAtMostAsync(request, CatalogueRules.MaxImageBytes, ct);
        if (bytes is null)
        {
            return ApiProblem.Validation("image", "Use a picture of at most 2 MB.");
        }

        var info = ImageHeader.Read(bytes);
        if (info is null || !string.Equals(info.ContentType, contentType, StringComparison.OrdinalIgnoreCase))
        {
            return ApiProblem.Validation("image", $"The file is not a {Describe(contentType)} image.");
        }

        if (info.Width > CatalogueRules.MaxImageSide || info.Height > CatalogueRules.MaxImageSide)
        {
            return ApiProblem.Validation("image", $"Use a picture of at most {CatalogueRules.MaxImageSide} pixels a side.");
        }

        var key = ImageKeys.For(bytes, info.ContentType);
        await store.SaveAsync(key, bytes, ct);
        var last = await db.ProductImages().Where(i => i.ProductId == id).MaxAsync(i => (int?)i.SortOrder, ct);
        var image = new ProductImage
        {
            ProductId = id,
            Key = key,
            ContentType = info.ContentType,
            Width = info.Width,
            Height = info.Height,
            ByteSize = bytes.Length,
            AltText = alt.Trim(),
            SortOrder = (last ?? -1) + 1,
        };
        db.Add(image);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/products/{id}/images/{image.Id}", ToResponse(image));
    }

    private static async Task<Results<Ok<ProductImageResponse>, ProblemHttpResult>> UpdateAsync(
        int id, int imageId, UpdateProductImageRequest request, AppDbContext db, CancellationToken ct)
    {
        var image = await db.ProductImages().SingleOrDefaultAsync(i => i.Id == imageId && i.ProductId == id, ct);
        if (image is null)
        {
            return NotFound();
        }

        image.AltText = request.AltText.Trim();
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(image));
    }

    private static async Task<Results<Ok<List<ProductImageResponse>>, ValidationProblem, ProblemHttpResult>> OrderAsync(
        int id, OrderProductImagesRequest request, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Products().AnyAsync(p => p.Id == id, ct))
        {
            return NotFound();
        }

        var images = await db.ProductImages().Where(i => i.ProductId == id).ToListAsync(ct);
        var ids = request.ImageIds;
        if (ids.Count != images.Count || ids.Distinct().Count() != ids.Count || !ids.All(i => images.Any(image => image.Id == i)))
        {
            return ApiProblem.Validation("imageIds", "List each of the product's pictures once.");
        }

        var positions = ids.Select((imageId, position) => (imageId, position)).ToDictionary(p => p.imageId, p => p.position);
        foreach (var image in images)
        {
            image.SortOrder = positions[image.Id];
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(images.OrderBy(i => i.SortOrder).Select(ToResponse).ToList());
    }

    /// <summary>Deletes the picture and renumbers the others; its file goes when no other picture uses it.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        int id, int imageId, AppDbContext db, IImageStore store, CancellationToken ct)
    {
        var images = await db.ProductImages().Where(i => i.ProductId == id).OrderBy(i => i.SortOrder).ToListAsync(ct);
        var image = images.SingleOrDefault(i => i.Id == imageId);
        if (image is null)
        {
            return NotFound();
        }

        db.Remove(image);
        var position = 0;
        foreach (var other in images.Where(i => i.Id != imageId))
        {
            other.SortOrder = position++;
        }

        await db.SaveChangesAsync(ct);
        if (!await db.ProductImages().AnyAsync(i => i.Key == image.Key, ct))
        {
            await store.DeleteAsync(image.Key, ct);
        }

        return TypedResults.NoContent();
    }

    internal static ProductImageResponse ToResponse(ProductImage image) => new(
        image.Id,
        ImageUrlPrefix + image.Key,
        image.ContentType,
        image.Width,
        image.Height,
        image.ByteSize,
        image.AltText,
        image.SortOrder);

    /// <summary>The body, or null when it is longer than <paramref name="limit"/> bytes.</summary>
    private static async Task<byte[]?> ReadAtMostAsync(HttpRequest request, int limit, CancellationToken ct)
    {
        if (request.ContentLength > limit)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > limit)
            {
                return null;
            }
        }

        return buffer.ToArray();
    }

    private static string Describe(string contentType) => contentType switch
    {
        ImageHeader.Png => "PNG",
        ImageHeader.Jpeg => "JPEG",
        _ => "WebP",
    };

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The product or picture");
}

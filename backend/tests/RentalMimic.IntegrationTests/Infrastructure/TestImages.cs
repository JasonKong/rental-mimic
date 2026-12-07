using System.Buffers.Binary;
using System.Text;
using RentalMimic.Api.Infrastructure.Storage;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// Image files with real headers and made-up content: the API reads only a file's header
/// (<see cref="ImageHeader"/>), so these upload as pictures of the size they say. <c>salt</c>
/// makes files of the same size differ, so they get different keys.
/// </summary>
internal static class TestImages
{
    public static byte[] Png(int width = 640, int height = 480, string salt = "") =>
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0, 0, 0, 13, .. "IHDR"u8, .. BigEndian(width), .. BigEndian(height), 8, 2, 0, 0, 0, 0, 0, 0, 0,
        .. Encoding.UTF8.GetBytes(salt),
    ];

    public static byte[] Jpeg(int width = 640, int height = 480, string salt = "") =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x10, .. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0,
        0xFF, 0xC0, 0x00, 0x11, 8, .. BigEndian16(height), .. BigEndian16(width), 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1,
        .. Encoding.UTF8.GetBytes(salt),
        0xFF, 0xD9,
    ];

    public static byte[] WebP(int width = 640, int height = 480, string salt = "")
    {
        var bits = (uint)(width - 1) | ((uint)(height - 1) << 14);
        byte[] lossless = [0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24), 0, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(salt)];
        return [.. "RIFF"u8, .. LittleEndian(4 + 8 + lossless.Length), .. "WEBP"u8, .. "VP8L"u8, .. LittleEndian(lossless.Length), .. lossless];
    }

    /// <summary>Adds a picture to <paramref name="product"/> straight into the database and the image store.</summary>
    public static async Task<ProductImage> CreateImageAsync(
        this ApiFactory api, Product product, string altText, int sortOrder = 0, byte[]? bytes = null)
    {
        bytes ??= Png(salt: $"{product.Sku} {sortOrder}");
        var info = ImageHeader.Read(bytes)!;
        var key = ImageKeys.For(bytes, info.ContentType);
        await api.Images.SaveAsync(key, bytes, TestContext.Current.CancellationToken);
        var image = new ProductImage
        {
            ProductId = product.Id,
            Key = key,
            ContentType = info.ContentType,
            Width = info.Width,
            Height = info.Height,
            ByteSize = bytes.Length,
            AltText = altText,
            SortOrder = sortOrder,
        };
        await api.SaveAsync(image);
        return image;
    }

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] BigEndian16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] LittleEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }
}

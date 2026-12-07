using System.Buffers.Binary;
using RentalMimic.Api.Infrastructure.Storage;

namespace RentalMimic.UnitTests.Infrastructure;

/// <summary>The design's M11 image reader: PNG, JPEG and WebP headers give their type and size; anything else gives nothing.</summary>
public sealed class ImageHeaderTests
{
    [Fact]
    public void A_PNG_gives_its_size_from_IHDR() =>
        Assert.Equal(new ImageInfo("image/png", 640, 480), ImageHeader.Read(Png(640, 480)));

    [Fact]
    public void A_JPEG_gives_its_size_from_the_first_frame_header_after_other_segments()
    {
        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, .. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0,
            0xFF, 0xE1, 0x00, 0x04, 0xAA, 0xBB, // An EXIF-like segment to skip.
            0xFF, 0xDB, 0x00, 0x03, 0x00, // A quantisation table to skip.
            0xFF, 0xFF, // A fill byte.
            0xFF, 0xC2, 0x00, 0x11, 8, 0x01, 0xE0, 0x02, 0x80, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1,
            0xFF, 0xD9,
        ];

        Assert.Equal(new ImageInfo("image/jpeg", 640, 480), ImageHeader.Read(jpeg));
    }

    [Fact]
    public void A_lossy_WebP_gives_its_size_from_the_key_frame()
    {
        byte[] frame = [0x30, 0x01, 0x00, 0x9D, 0x01, 0x2A, .. Little16(1920), .. Little16(1080)];

        Assert.Equal(new ImageInfo("image/webp", 1920, 1080), ImageHeader.Read(WebP("VP8 ", frame)));
    }

    [Fact]
    public void A_lossless_WebP_gives_its_size_less_one_in_14_bits_each()
    {
        var bits = (uint)(300 - 1) | ((uint)(200 - 1) << 14);
        byte[] header = [0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24), 0, 0, 0, 0, 0];

        Assert.Equal(new ImageInfo("image/webp", 300, 200), ImageHeader.Read(WebP("VP8L", header)));
    }

    [Fact]
    public void An_extended_WebP_gives_its_canvas_size()
    {
        byte[] header = [0x10, 0, 0, 0, .. Little24(4000 - 1), .. Little24(3000 - 1)];

        Assert.Equal(new ImageInfo("image/webp", 4000, 3000), ImageHeader.Read(WebP("VP8X", header)));
    }

    public static TheoryData<string, byte[]> BadInput() => new()
    {
        { "empty", [] },
        { "text", "hello, not a picture"u8.ToArray() },
        { "a GIF", [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0] },
        { "an SVG", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray() },
        { "a PNG cut short", Png(640, 480)[..20] },
        { "a PNG whose first chunk is not IHDR", [.. Png(640, 480)[..12], .. "IDAT"u8, .. Png(640, 480)[16..]] },
        { "a PNG of zero width", Png(0, 480) },
        { "a JPEG with no frame header", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0, 0, 0xFF, 0xD9] },
        { "a JPEG with a broken segment", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0, 0, 0x12, 0x34] },
        { "a JPEG with a zero-length segment", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x00, 0, 0] },
        { "a JPEG cut in its frame header", [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 8, 0x01] },
        { "a WebP cut short", WebP("VP8 ", [0x30, 0x01]) },
        { "a lossy WebP without its start code", WebP("VP8 ", [0x30, 0x01, 0x00, 0x00, 0x00, 0x00, 0x80, 0x07, 0x38, 0x04]) },
        { "a lossless WebP without its signature", WebP("VP8L", [0x00, 1, 2, 3, 4, 0, 0, 0, 0, 0]) },
        { "a RIFF that is not a WebP", [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVE"u8, .. new byte[20]] },
        { "a WebP of an unknown chunk", WebP("ALPH", new byte[10]) },
    };

    [Theory]
    [MemberData(nameof(BadInput))]
    public void Anything_else_gives_nothing(string what, byte[] bytes)
    {
        Assert.NotNull(what);
        Assert.Null(ImageHeader.Read(bytes));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.png", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.jpg", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.webp", true)]
    [InlineData("0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef.png", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde.png", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.gif", false)]
    [InlineData("../0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.png", false)]
    [InlineData(null, false)]
    public void A_key_is_a_hex_SHA_256_and_an_image_extension(string? key, bool valid) =>
        Assert.Equal(valid, ImageKeys.IsValid(key));

    [Fact]
    public void The_same_bytes_give_the_same_key_and_the_key_names_the_type()
    {
        var png = Png(10, 10);

        Assert.Equal(ImageKeys.For(png, "image/png"), ImageKeys.For(png.ToArray(), "image/png"));
        Assert.EndsWith(".png", ImageKeys.For(png, "image/png"), StringComparison.Ordinal);
        Assert.Equal("image/webp", ImageKeys.ContentTypeOf(ImageKeys.For(png, "image/webp")));
    }

    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[33];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8];
        signature.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        bytes[24] = 8;
        bytes[25] = 2;
        return bytes;
    }

    private static byte[] WebP(string chunk, byte[] data)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, data.Length);
        var riff = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(riff, 4 + 8 + data.Length);
        return [.. "RIFF"u8, .. riff, .. "WEBP"u8, .. System.Text.Encoding.ASCII.GetBytes(chunk), .. size, .. data];
    }

    private static byte[] Little16(int value) => [(byte)value, (byte)(value >> 8)];

    private static byte[] Little24(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16)];
}

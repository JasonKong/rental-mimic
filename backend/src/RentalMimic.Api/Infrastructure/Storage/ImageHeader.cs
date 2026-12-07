using System.Buffers.Binary;

namespace RentalMimic.Api.Infrastructure.Storage;

/// <summary>What an image's header says it is.</summary>
public sealed record ImageInfo(string ContentType, int Width, int Height);

/// <summary>
/// Reads an image's type and size from its first bytes: PNG, JPEG or WebP (M11). Pure: no
/// imaging library, no I/O. Anything it does not recognise, or a header that is cut short or
/// names a zero size, gives null; it never throws for bad input.
/// </summary>
public static class ImageHeader
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string WebP = "image/webp";

    /// <summary>The types an upload may have, with the extension their stored files get.</summary>
    public static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Png] = "png",
        [Jpeg] = "jpg",
        [WebP] = "webp",
    };

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static ImageInfo? Read(ReadOnlySpan<byte> bytes)
    {
        var info = bytes.StartsWith(PngSignature) ? ReadPng(bytes)
            : bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? ReadJpeg(bytes)
            : bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8) ? ReadWebP(bytes)
            : null;
        return info is { Width: > 0, Height: > 0 } ? info : null;
    }

    /// <summary>The first chunk is IHDR: width and height, four bytes each, big-endian.</summary>
    private static ImageInfo? ReadPng(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 24 || !bytes[12..16].SequenceEqual("IHDR"u8))
        {
            return null;
        }

        var width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..20]);
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes[20..24]);
        return new ImageInfo(Png, width, height);
    }

    /// <summary>
    /// Walks the segments after the start-of-image marker to the first start-of-frame (SOF0 to
    /// SOF15, less DHT, JPG and DAC), which holds the height and then the width, two bytes each.
    /// </summary>
    private static ImageInfo? ReadJpeg(ReadOnlySpan<byte> bytes)
    {
        var position = 2;
        while (position + 4 <= bytes.Length)
        {
            if (bytes[position] != 0xFF)
            {
                return null;
            }

            var marker = bytes[position + 1];
            if (marker == 0xFF)
            {
                position++; // Fill byte.
                continue;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                position += 2; // Markers without a length.
                continue;
            }

            if (marker is 0xD9 or 0xDA)
            {
                return null; // End of image, or the scan, before any frame header.
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(position + 2, 2));
            if (length < 2)
            {
                return null;
            }

            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (position + 9 > bytes.Length)
                {
                    return null;
                }

                var height = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(position + 5, 2));
                var width = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(position + 7, 2));
                return new ImageInfo(Jpeg, width, height);
            }

            position += 2 + length;
        }

        return null;
    }

    /// <summary>The first chunk after the RIFF header is VP8 (lossy), VP8L (lossless) or VP8X (extended).</summary>
    private static ImageInfo? ReadWebP(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 30)
        {
            return null;
        }

        var chunk = bytes[12..16];
        if (chunk.SequenceEqual("VP8 "u8))
        {
            // A key frame: three bytes of frame tag, the start code 9D 01 2A, then 14-bit sizes.
            if (bytes[23] != 0x9D || bytes[24] != 0x01 || bytes[25] != 0x2A)
            {
                return null;
            }

            return new ImageInfo(
                WebP,
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[26..28]) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..30]) & 0x3FFF);
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            // The signature 0x2F, then 14 bits of width less one and 14 of height less one.
            if (bytes[20] != 0x2F)
            {
                return null;
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes[21..25]);
            return new ImageInfo(WebP, (int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk.SequenceEqual("VP8X"u8))
        {
            // Four bytes of flags, then the canvas width and height less one, 24 bits each.
            return new ImageInfo(WebP, ReadUInt24(bytes[24..27]) + 1, ReadUInt24(bytes[27..30]) + 1);
        }

        return null;
    }

    private static int ReadUInt24(ReadOnlySpan<byte> bytes) => bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);
}

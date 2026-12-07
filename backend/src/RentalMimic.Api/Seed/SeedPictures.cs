using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RentalMimic.Api.Seed;

/// <summary>
/// The seeded products' pictures (M11): a flat drawing of a machine in its top-level category's
/// colour, made in code so the demo has pictures and no photograph is involved. The SKU picks
/// the drawing's proportions, so products differ.
/// </summary>
internal static class SeedPictures
{
    public const int Width = 480;
    public const int Height = 360;

    private static readonly Dictionary<string, uint> Colours = new(StringComparer.Ordinal)
    {
        ["Earthmoving"] = 0xD9822B,
        ["Access"] = 0x2B6CB0,
        ["Power and air"] = 0x2F855A,
        ["Site equipment"] = 0x6B46C1,
    };

    public static byte[] Draw(string topCategory, string sku)
    {
        var colour = Colours.GetValueOrDefault(topCategory, 0x4A5568u);
        var seed = Stable(sku);
        var background = Mix(colour, 0xFFFFFF, 0.88);
        var ground = Mix(colour, 0xFFFFFF, 0.6);
        var cab = Mix(colour, 0x000000, 0.25);
        var window = Mix(colour, 0xFFFFFF, 0.7);
        const uint Tyre = 0x2D3748;

        var bodyLeft = 100 + (int)(seed % 50);
        var bodyRight = 330 + (int)(seed / 50 % 40);
        const int BodyTop = 185;
        const int BodyBottom = 265;
        var cabOnLeft = (seed & 0x100) != 0;
        var cabLeft = cabOnLeft ? bodyLeft + 10 : bodyRight - 85;
        var wheels = (seed & 0x200) != 0 ? 3 : 2;
        var hasArm = (seed & 0x400) != 0;
        var armFrom = (X: cabOnLeft ? bodyRight - 20.0 : bodyLeft + 20.0, Y: BodyTop + 5.0);
        var armTo = (X: cabOnLeft ? bodyRight + 70.0 : bodyLeft - 70.0, Y: 95.0);

        return PngWriter.Write(Width, Height, (x, y) =>
        {
            for (var wheel = 0; wheel < wheels; wheel++)
            {
                var centre = bodyLeft + 30 + wheel * (bodyRight - bodyLeft - 60) / (wheels - 1);
                if (Square(x - centre) + Square(y - 275) <= Square(26))
                {
                    return Tyre;
                }
            }

            if (hasArm && DistanceToSegment(x, y, armFrom, armTo) <= 9)
            {
                return cab;
            }

            if (x >= cabLeft + 12 && x < cabLeft + 63 && y >= 132 && y < 172)
            {
                return window;
            }

            if (x >= cabLeft && x < cabLeft + 75 && y >= 120 && y < BodyTop)
            {
                return cab;
            }

            if (x >= bodyLeft && x < bodyRight && y >= BodyTop && y < BodyBottom)
            {
                return colour;
            }

            return y >= 290 ? ground : background;
        });
    }

    private static int Square(int value) => value * value;

    private static double DistanceToSegment(int x, int y, (double X, double Y) a, (double X, double Y) b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        var (nearestX, nearestY) = (a.X + t * dx, a.Y + t * dy);
        return Math.Sqrt((x - nearestX) * (x - nearestX) + (y - nearestY) * (y - nearestY));
    }

    private static uint Mix(uint colour, uint with, double amount)
    {
        uint Channel(int shift) =>
            (uint)Math.Round(((colour >> shift) & 0xFF) * (1 - amount) + ((with >> shift) & 0xFF) * amount) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    /// <summary>The same number for the same SKU on every run (string.GetHashCode differs between runs).</summary>
    private static uint Stable(string text)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash = (hash ^ b) * 16777619u;
        }

        return hash;
    }
}

/// <summary>A minimal PNG encoder: 8-bit RGB, no filtering, zlib-compressed.</summary>
internal static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>A PNG of the given size whose pixel at (x, y) is <paramref name="rgb"/>(x, y), as 0xRRGGBB.</summary>
    public static byte[] Write(int width, int height, Func<int, int, uint> rgb)
    {
        var stride = width * 3 + 1;
        var raw = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var row = y * stride; // raw[row] stays 0: filter type None.
            for (var x = 0; x < width; x++)
            {
                var pixel = rgb(x, y);
                raw[row + 1 + x * 3] = (byte)(pixel >> 16);
                raw[row + 2 + x * 3] = (byte)(pixel >> 8);
                raw[row + 3 + x * 3] = (byte)pixel;
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), height);
        header[8] = 8; // Bit depth.
        header[9] = 2; // Colour type: RGB.

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream png, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        png.Write(typeBytes);
        png.Write(data);
        var crc = Crc(Crc(0xFFFFFFFFu, typeBytes), data) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        png.Write(number);
    }

    private static uint Crc(uint crc, byte[] bytes)
    {
        foreach (var b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}

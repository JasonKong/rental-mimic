using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// An authenticator app's codes (RFC 6238: HMAC-SHA1, 30-second steps, six digits), from the key
/// the API gives as text. Identity checks codes against the system clock, so these use it too,
/// not the tests' fake clock.
/// </summary>
public static class Totp
{
    /// <summary>The code for the current 30-second step.</summary>
    public static string Code(string sharedKey) => CodeAt(sharedKey, Step(DateTimeOffset.UtcNow));

    /// <summary>A six-digit code that no step Identity accepts now (two either side) gives.</summary>
    public static string WrongCode(string sharedKey)
    {
        var now = Step(DateTimeOffset.UtcNow);
        var accepted = Enumerable.Range(-3, 7).Select(i => CodeAt(sharedKey, now + i)).ToHashSet();
        var candidate = 0;
        while (accepted.Contains(candidate.ToString("D6", CultureInfo.InvariantCulture)))
        {
            candidate++;
        }

        return candidate.ToString("D6", CultureInfo.InvariantCulture);
    }

    private static long Step(DateTimeOffset time) => time.ToUnixTimeSeconds() / 30;

    private static string CodeAt(string sharedKey, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(FromBase32(sharedKey), counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>RFC 4648 base32, ignoring spaces and case, as authenticator apps read keys.</summary>
    private static byte[] FromBase32(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.ToUpperInvariant().Where(c => c != ' ' && c != '='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)(buffer >> bits));
                buffer &= (1 << bits) - 1;
            }
        }

        return [.. bytes];
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// Stripe's webhook signature (M14): the <c>Stripe-Signature</c> header carries a timestamp
/// <c>t</c> and one or more <c>v1</c> signatures, each an HMAC-SHA256 of <c>{t}.{body}</c> keyed
/// with the endpoint's signing secret. The fake provider signs its events the same way with a
/// secret of its own, so both pass through one check.
/// </summary>
public static class StripeSignature
{
    public const string HeaderName = "Stripe-Signature";

    /// <summary>How far the header's timestamp may be from the app's clock, either way.</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    /// <summary>The header for a body signed at <paramref name="at"/>.</summary>
    public static string Header(ReadOnlySpan<byte> body, string secret, DateTimeOffset at)
    {
        var timestamp = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return $"t={timestamp},v1={Convert.ToHexStringLower(Sign(timestamp, body, secret))}";
    }

    /// <summary>
    /// Whether the header signs this body with this secret, at a time within <see cref="Tolerance"/>
    /// of <paramref name="now"/>. A missing or malformed header is not valid.
    /// </summary>
    public static bool IsValid(ReadOnlySpan<byte> body, string? header, string secret, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(header) || string.IsNullOrEmpty(secret))
        {
            return false;
        }

        string? timestamp = null;
        var signatures = new List<byte[]>();
        foreach (var part in header.Split(','))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2)
            {
                continue;
            }

            var (key, value) = (pair[0].Trim(), pair[1].Trim());
            if (key == "t")
            {
                timestamp = value;
            }
            else if (key == "v1" && value.Length == 64 && TryHex(value, out var signature))
            {
                signatures.Add(signature);
            }
        }

        if (timestamp is null
            || signatures.Count == 0
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return false;
        }

        if ((now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Tolerance)
        {
            return false;
        }

        var expected = Sign(timestamp, body, secret);
        return signatures.Exists(signature => CryptographicOperations.FixedTimeEquals(signature, expected));
    }

    private static byte[] Sign(string timestamp, ReadOnlySpan<byte> body, string secret)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed.AsSpan(prefix.Length));
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
    }

    private static bool TryHex(string value, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromHexString(value);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }
}

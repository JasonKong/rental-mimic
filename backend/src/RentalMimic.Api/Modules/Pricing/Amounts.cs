using System.Globalization;
using System.Text.RegularExpressions;

namespace RentalMimic.Api.Modules.Pricing;

/// <summary>
/// Amounts travel as strings, such as <c>"180.00"</c>, so JavaScript never turns them into
/// floating point. Rates are whole cents up to 9,999,999.99.
/// </summary>
public static partial class Amounts
{
    public const string Example = "Enter an amount in whole cents, such as 180.00.";

    public static bool TryParse(string? text, out decimal amount)
    {
        amount = 0;
        var trimmed = text?.Trim();
        return trimmed is not null
            && AmountPattern().IsMatch(trimmed)
            && decimal.TryParse(trimmed, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    public static decimal? ParseOrNull(string? text) => TryParse(text, out var amount) ? amount : null;

    public static string Format(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^[0-9]{1,7}(\.[0-9]{1,2})?\z")]
    private static partial Regex AmountPattern();
}

namespace RentalMimic.Api.Modules.Billing;

/// <summary>Invoice numbers: the region's code, <c>INV</c> and six digits, such as <c>NTH-INV-000123</c>.</summary>
public static class InvoiceNumber
{
    public static string For(string regionCode, int sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(regionCode);
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{regionCode}-INV-{sequence:D6}");
    }
}

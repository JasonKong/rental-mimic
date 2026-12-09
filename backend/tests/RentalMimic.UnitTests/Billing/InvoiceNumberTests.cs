using RentalMimic.Api.Modules.Billing;

namespace RentalMimic.UnitTests.Billing;

/// <summary>Invoice numbers: the region's code, INV and six digits.</summary>
public sealed class InvoiceNumberTests
{
    [Theory]
    [InlineData("NTH", 1, "NTH-INV-000001")]
    [InlineData("AUS", 123, "AUS-INV-000123")]
    [InlineData("NTH", 999999, "NTH-INV-999999")]
    [InlineData("NTH", 1234567, "NTH-INV-1234567")]
    public void It_is_the_region_inv_and_the_sequence_in_six_digits(string region, int sequence, string expected) =>
        Assert.Equal(expected, InvoiceNumber.For(region, sequence));

    [Fact]
    public void The_sequence_starts_at_one_and_the_region_is_needed()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => InvoiceNumber.For("NTH", 0));
        Assert.Throws<ArgumentException>(() => InvoiceNumber.For(" ", 1));
    }
}

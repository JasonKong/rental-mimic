using RentalMimic.Api.Modules.Shop;

namespace RentalMimic.UnitTests.Shop;

/// <summary>The design's M13 rule that the public sees a band, not a count.</summary>
public sealed class AvailabilityBandTests
{
    [Theory]
    [InlineData(0, 1, PublicAvailabilityBand.None)]
    [InlineData(1, 1, PublicAvailabilityBand.Few)]
    [InlineData(2, 1, PublicAvailabilityBand.Few)]
    [InlineData(3, 1, PublicAvailabilityBand.Available)]
    [InlineData(2, 3, PublicAvailabilityBand.None)]
    [InlineData(3, 3, PublicAvailabilityBand.Few)]
    [InlineData(4, 3, PublicAvailabilityBand.Few)]
    [InlineData(5, 3, PublicAvailabilityBand.Available)]
    [InlineData(40, 20, PublicAvailabilityBand.Available)]
    public void The_band_follows_how_many_units_beyond_those_asked_for_are_free(int free, int quantity, PublicAvailabilityBand band) =>
        Assert.Equal(band, AvailabilityBand.Of(free, quantity));

    [Fact]
    public void More_free_units_never_give_a_worse_band_and_none_means_too_few()
    {
        foreach (var quantity in Enumerable.Range(1, PublicAvailabilityEndpoints.MaxQuantity))
        {
            foreach (var free in Enumerable.Range(0, 60))
            {
                Assert.True(Rank(AvailabilityBand.Of(free + 1, quantity)) >= Rank(AvailabilityBand.Of(free, quantity)));
                Assert.Equal(free < quantity, AvailabilityBand.Of(free, quantity) == PublicAvailabilityBand.None);
            }
        }
    }

    private static int Rank(PublicAvailabilityBand band) => band switch
    {
        PublicAvailabilityBand.None => 0,
        PublicAvailabilityBand.Few => 1,
        _ => 2,
    };
}

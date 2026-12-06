using RentalMimic.Api.Infrastructure.Http;

namespace RentalMimic.UnitTests.Infrastructure;

public sealed class PagingTests
{
    [Theory]
    [InlineData(null, null, 1, 20)]
    [InlineData(3, 50, 3, 50)]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-4, 500, 1, 100)]
    public void Page_and_size_are_clamped(int? page, int? size, int expectedPage, int expectedSize)
    {
        Assert.Equal((expectedPage, expectedSize), Paging.Normalize(page, size));
    }
}

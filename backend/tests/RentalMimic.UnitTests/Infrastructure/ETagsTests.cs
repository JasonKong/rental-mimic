using Microsoft.AspNetCore.Http;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;

namespace RentalMimic.UnitTests.Infrastructure;

public sealed class ETagsTests
{
    private static readonly byte[] Version = [0, 0, 0, 0, 0, 0, 7, 209];

    [Fact]
    public void A_formatted_etag_parses_back_to_the_same_version()
    {
        var etag = ETags.Format(Version);

        Assert.Equal("\"AAAAAAAAB9E=\"", etag);
        Assert.True(ETags.TryParse(etag, out var parsed));
        Assert.Equal(Version, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AAAAAAAAB9E=")]
    [InlineData("W/\"AAAAAAAAB9E=\"")]
    [InlineData("\"not base64!\"")]
    [InlineData("\"AAAAAA==\"")]
    public void Anything_but_one_strong_eight_byte_tag_is_rejected(string? value)
    {
        Assert.False(ETags.TryParse(value, out _));
    }

    [Fact]
    public void A_missing_if_match_is_428_version_required()
    {
        var problem = ETags.CheckIfMatch(new DefaultHttpContext().Request, Version);

        Assert.NotNull(problem);
        Assert.Equal(StatusCodes.Status428PreconditionRequired, problem.StatusCode);
        Assert.Equal(ErrorCodes.VersionRequired, problem.ProblemDetails.Extensions[ApiProblem.CodeKey]);
    }

    [Theory]
    [InlineData("\"AAAAAAAAB9I=\"")]
    [InlineData("W/\"AAAAAAAAB9E=\"")]
    [InlineData("*")]
    public void An_if_match_that_does_not_match_is_412_stale_version(string ifMatch)
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.IfMatch = ifMatch;

        var problem = ETags.CheckIfMatch(request, Version);

        Assert.NotNull(problem);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, problem.StatusCode);
        Assert.Equal(ErrorCodes.StaleVersion, problem.ProblemDetails.Extensions[ApiProblem.CodeKey]);
    }

    [Fact]
    public void A_matching_if_match_passes()
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.IfMatch = ETags.Format(Version);

        Assert.Null(ETags.CheckIfMatch(request, Version));
    }
}

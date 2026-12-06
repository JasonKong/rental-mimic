using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.UnitTests.Infrastructure;

public sealed class ErrorsTests
{
    [Theory]
    [InlineData(400, "BAD_REQUEST")]
    [InlineData(401, "UNAUTHENTICATED")]
    [InlineData(403, "FORBIDDEN")]
    [InlineData(404, "NOT_FOUND")]
    [InlineData(405, "METHOD_NOT_ALLOWED")]
    [InlineData(409, "CONFLICT")]
    [InlineData(412, "STALE_VERSION")]
    [InlineData(415, "UNSUPPORTED_MEDIA_TYPE")]
    [InlineData(428, "VERSION_REQUIRED")]
    [InlineData(500, "INTERNAL_ERROR")]
    [InlineData(503, "INTERNAL_ERROR")]
    public void Each_status_has_a_default_code(int status, string code)
    {
        Assert.Equal(code, ErrorCodes.ForStatus(status));
    }

    [Fact]
    public async Task A_concurrency_exception_becomes_412_stale_version()
    {
        var (handler, context, body) = CreateHandler();

        var handled = await handler.TryHandleAsync(
            context, new DbUpdateConcurrencyException(), TestContext.Current.CancellationToken);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, context.Response.StatusCode);
        using var json = JsonDocument.Parse(body.ToArray());
        Assert.Equal("STALE_VERSION", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(412, json.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task An_unexpected_exception_is_left_to_the_default_500_handler()
    {
        var (handler, context, _) = CreateHandler();

        var handled = await handler.TryHandleAsync(
            context, new InvalidOperationException("boom"), TestContext.Current.CancellationToken);

        Assert.False(handled);
    }

    private static (ApiExceptionHandler Handler, HttpContext Context, MemoryStream Body) CreateHandler()
    {
        var services = new ServiceCollection().AddLogging().AddApiProblemDetails().BuildServiceProvider();
        var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = body;
        var handler = new ApiExceptionHandler(services.GetRequiredService<IProblemDetailsService>());
        return (handler, context, body);
    }
}

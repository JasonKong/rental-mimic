using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.Api.Infrastructure.Http;

/// <summary>
/// The API accepts JSON request bodies only. A form or plain-text post (what another site can
/// send without a CORS preflight) is refused with 415 before it reaches any endpoint.
/// </summary>
public sealed class JsonOnlyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (request.Path.StartsWithSegments("/api") && !IsAllowed(request))
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            await ApiProblem
                .Create(
                    StatusCodes.Status415UnsupportedMediaType,
                    ErrorCodes.UnsupportedMediaType,
                    "The request body must be JSON.",
                    "Send Content-Type: application/json.")
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    private static bool IsAllowed(HttpRequest request)
    {
        var hasBody = request.ContentLength > 0 || request.Headers.TransferEncoding.Count > 0;
        if (string.IsNullOrEmpty(request.ContentType))
        {
            return !hasBody;
        }

        return request.HasJsonContentType();
    }
}

using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.Api.Infrastructure.Idempotency;

/// <summary>
/// The request type of an endpoint that reads no body, for <see cref="IdempotencyKeys.WithIdempotency{TRequest}"/>:
/// a key then stands for the method, the path and the query.
/// </summary>
public sealed class NoRequestBody
{
    private NoRequestBody()
    {
    }
}

/// <summary>
/// Makes a request with an <c>Idempotency-Key</c> header safe to send again: the first one runs and
/// its response is kept for 24 hours; a repeat with the same key and the same request gets that
/// response again without running; the same key with a different request is refused with 422.
/// Requests without the header run as usual. The request is what the endpoint read into
/// <typeparamref name="TRequest"/>, so the JSON's layout does not matter, only its content.
/// </summary>
public sealed class IdempotencyFilter<TRequest>(IServiceScopeFactory scopes, IOptions<JsonOptions> json) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!http.Request.Headers.TryGetValue(IdempotencyKeys.HeaderName, out var values))
        {
            return await next(context);
        }

        var key = values.Count == 1 ? values[0] : null;
        if (!IdempotencyKeys.IsKey(key))
        {
            return ApiProblem.Create(
                StatusCodes.Status400BadRequest,
                ErrorCodes.BadRequest,
                $"The {IdempotencyKeys.HeaderName} header must be 1 to {IdempotencyRecordConfiguration.MaxKeyLength} visible ASCII characters.");
        }

        var userId = UserId(http.User)
            ?? throw new InvalidOperationException($"{IdempotencyKeys.HeaderName} needs a signed-in user.");
        var hash = Hash(http.Request, context.Arguments.OfType<TRequest>().FirstOrDefault());
        var ct = http.RequestAborted;

        // A scope of its own, so the endpoint's change tracker and transaction stay its own.
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IdempotencyStore>();
        switch (await store.ClaimAsync(userId, key!, hash, ct))
        {
            case IdempotencyClaim.Replay replay:
                return new ReplayResult(replay.StatusCode, replay.ContentType, replay.Body);
            case IdempotencyClaim.Reused:
                return ApiProblem.Create(
                    StatusCodes.Status422UnprocessableEntity,
                    ErrorCodes.IdempotencyKeyReused,
                    $"This {IdempotencyKeys.HeaderName} was used for a different request.",
                    "Send a new key with a new request.");
            case IdempotencyClaim.InProgress:
                return ApiProblem.Conflict(
                    ErrorCodes.Conflict,
                    $"A request with this {IdempotencyKeys.HeaderName} is still running.",
                    "Wait for its answer, then send the request again with the same key to get it.");
            case IdempotencyClaim.Claimed claimed:
                return await RunAndKeepAsync(context, next, store, claimed.RecordId);
            default:
                throw new InvalidOperationException("Unknown claim.");
        }
    }

    private static async Task<object?> RunAndKeepAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next, IdempotencyStore store, int recordId)
    {
        var http = context.HttpContext;
        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        try
        {
            var result = await next(context);
            http.Response.Body = buffer;
            await (result as IResult ?? TypedResults.Ok(result)).ExecuteAsync(http);
        }
        catch
        {
            http.Response.Body = original;
            await store.ReleaseAsync(recordId, CancellationToken.None);
            throw;
        }

        http.Response.Body = original;
        var status = http.Response.StatusCode;
        if (status >= StatusCodes.Status500InternalServerError)
        {
            await store.ReleaseAsync(recordId, CancellationToken.None);
        }
        else
        {
            var body = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            await store.CompleteAsync(recordId, status, http.Response.ContentType, body, CancellationToken.None);
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(original, http.RequestAborted);
        return Results.Empty;
    }

    private byte[] Hash(HttpRequest request, TRequest? body)
    {
        var text = string.Join(
            '\n',
            request.Method,
            request.Path.Value,
            request.QueryString.Value,
            JsonSerializer.Serialize(body, json.Value.SerializerOptions));
        return SHA256.HashData(Encoding.UTF8.GetBytes(text));
    }

    private static int? UserId(ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;

    /// <summary>A kept response, sent again as it was, marked as a replay.</summary>
    private sealed class ReplayResult(int statusCode, string? contentType, string? body) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = statusCode;
            httpContext.Response.Headers[IdempotencyKeys.ReplayedHeaderName] = "true";
            if (contentType is not null)
            {
                httpContext.Response.ContentType = contentType;
            }

            return string.IsNullOrEmpty(body) ? Task.CompletedTask : httpContext.Response.WriteAsync(body, httpContext.RequestAborted);
        }
    }
}

/// <summary>Marks an endpoint that takes an <c>Idempotency-Key</c>, for the OpenAPI document.</summary>
public sealed class IdempotentMetadata;

public static class IdempotencyKeys
{
    public const string HeaderName = "Idempotency-Key";

    /// <summary>Set on a response that was sent before and is being sent again.</summary>
    public const string ReplayedHeaderName = "Idempotent-Replayed";

    public static bool IsKey(string? key) =>
        key is { Length: > 0 and <= IdempotencyRecordConfiguration.MaxKeyLength } && key.All(c => c is >= '!' and <= '~');

    /// <summary>
    /// Takes an optional <c>Idempotency-Key</c>. Add it after <c>WithValidation</c>, so that a
    /// request that fails validation does not use up its key.
    /// </summary>
    public static RouteHandlerBuilder WithIdempotency<TRequest>(this RouteHandlerBuilder builder) =>
        builder
            .AddEndpointFilter<IdempotencyFilter<TRequest>>()
            .WithMetadata(new IdempotentMetadata())
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    public static IServiceCollection AddIdempotency(this IServiceCollection services) =>
        services.AddScoped<IdempotencyStore>().AddHostedService<IdempotencyCleanup>();
}

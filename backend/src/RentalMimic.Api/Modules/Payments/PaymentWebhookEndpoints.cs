using Microsoft.AspNetCore.Http.HttpResults;
using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// <c>POST /api/hooks/stripe</c> (M14): Stripe's events, signed. It reads the body as it came, since
/// the signature covers those bytes, and answers 200 to every event it has handled or set aside, so
/// the provider stops sending it, and 400 to one it cannot trust or read.
/// </summary>
public static class PaymentWebhookEndpoints
{
    /// <summary>Far more than any event this app reads; a larger body is refused unread.</summary>
    public const int MaxBodyBytes = 256 * 1024;

    public static RouteGroupBuilder MapPaymentWebhooks(this RouteGroupBuilder group)
    {
        group.MapPost("/stripe", ReceiveAsync).WithName("ReceiveStripeEvent");
        return group;
    }

    private static async Task<Results<Ok, ProblemHttpResult>> ReceiveAsync(HttpRequest request, IPaymentWebhooks webhooks, CancellationToken ct)
    {
        if (await ReadAsync(request, ct) is not { } body)
        {
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ErrorCodes.BadRequest, "The event is too large.");
        }

        return await webhooks.HandleAsync(body, request.Headers[StripeSignature.HeaderName].ToString(), ct) switch
        {
            WebhookOutcome.BadSignature => ApiProblem.Create(
                StatusCodes.Status400BadRequest, ErrorCodes.BadRequest, "The event's signature is missing, wrong or too old."),
            WebhookOutcome.Malformed => ApiProblem.Create(StatusCodes.Status400BadRequest, ErrorCodes.BadRequest, "The event cannot be read."),
            _ => TypedResults.Ok(),
        };
    }

    /// <summary>The body's bytes, or null when it is larger than <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<byte[]?> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using var body = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (body.Length + read > MaxBodyBytes)
            {
                return null;
            }

            body.Write(chunk, 0, read);
        }

        return body.ToArray();
    }
}

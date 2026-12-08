using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// A fake checkout session as its test page shows it (M14): what it is for, how much, until when,
/// and where the customer goes when they pay or give up.
/// </summary>
public sealed record FakeCheckoutResponse(
    string Session, string Description, Money Amount, CheckoutState State, DateTimeOffset ExpiresAt, string SuccessUrl, string CancelUrl);

/// <summary>
/// The fake provider's checkout (M14), for the storefront's test page: read a session and pay it.
/// Only the customer login whose deposit it is can; while Stripe is the provider, every session
/// is 404. The Shop module maps these under <c>/api/shop/fake-checkout</c>, behind its customers' sign-in.
/// Paying hands the session's signed event to the webhook's code, as Stripe's webhook would.
/// </summary>
public static partial class FakeCheckoutEndpoints
{
    public static RouteGroupBuilder MapFakeCheckout(this RouteGroupBuilder group)
    {
        group.MapGet("/{session}", GetAsync)
            .WithName("GetFakeCheckout")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/{session}/pay", PayAsync)
            .WithName("PayFakeCheckout")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return group;
    }

    private static async Task<Results<Ok<FakeCheckoutResponse>, ProblemHttpResult>> GetAsync(
        string session, HttpContext http, IPaymentGateway gateway, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return await FindAsync(session, gateway, db, user, ct) is { } found ? TypedResults.Ok(ToResponse(found)) : NotFound();
    }

    /// <summary>Pays the session, as the customer would on the provider's page; 409 once it is paid or expired.</summary>
    private static async Task<Results<Ok<FakeCheckoutResponse>, ProblemHttpResult>> PayAsync(
        string session,
        HttpContext http,
        IPaymentGateway gateway,
        AppDbContext db,
        ICurrentUser user,
        IPaymentWebhooks webhooks,
        IOptions<PaymentOptions> options,
        TimeProvider time,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await FindAsync(session, gateway, db, user, ct) is not { } found)
        {
            return NotFound();
        }

        if (((FakeGateway)gateway).Pay(found.Session.Id) is not { } paid)
        {
            return ApiProblem.Conflict(
                ErrorCodes.InvalidTransition,
                "This checkout is closed.",
                found.Session.State == CheckoutState.Complete ? "It is paid already." : "Its time has passed.");
        }

        // The provider has the money now; its event records it. If that fails, the deposit job
        // finds the session paid when it reads it at the deposit's time (M14-4).
        var body = ((FakeGateway)gateway).CompletedEvent(paid);
        try
        {
            await webhooks.HandleAsync(body, StripeSignature.Header(body, options.Value.Fake.WebhookSecret, time.GetUtcNow()), ct);
        }
        catch (DbUpdateException exception)
        {
            LogNotDelivered(loggers.CreateLogger(typeof(FakeCheckoutEndpoints)), exception, paid.Session.Id);
        }

        return TypedResults.Ok(ToResponse(paid));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The fake provider's event for session {SessionId} was not recorded.")]
    private static partial void LogNotDelivered(ILogger logger, Exception exception, string sessionId);

    /// <summary>The fake session, if the fake is the provider and the session pays the signed-in login's deposit.</summary>
    private static async Task<FakeSession?> FindAsync(string session, IPaymentGateway gateway, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (gateway is not FakeGateway fake
            || fake.Find(session) is not { } found
            || !int.TryParse(found.Request.Reference, NumberStyles.None, CultureInfo.InvariantCulture, out var paymentId))
        {
            return null;
        }

        var owner = await db.Payments().AsNoTracking().Where(p => p.Id == paymentId).Select(p => p.CreatedBy).SingleOrDefaultAsync(ct);
        return owner is not null && owner == user.UserId ? found : null;
    }

    private static FakeCheckoutResponse ToResponse(FakeSession found) => new(
        found.Session.Id,
        found.Request.Description,
        Money.Of(found.Request.Amount, found.Request.Currency),
        found.Session.State,
        found.Session.ExpiresAt,
        found.Request.SuccessUrl,
        found.Request.CancelUrl);

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The checkout");
}

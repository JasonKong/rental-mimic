using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// An online order's deposit as staff see it (M14): no checkout URL, and a refund's attempts, next
/// try and last error. <c>changedAt</c> is when its status last changed. The times are instants at
/// the branch's offset.
/// </summary>
public sealed record OrderDepositResponse(
    Money Amount,
    PaymentStatus Status,
    PaymentProvider Provider,
    DateTimeOffset PayBy,
    DateTimeOffset? PaidAt,
    DateTimeOffset? RefundedAt,
    DateTimeOffset ChangedAt,
    int RefundAttempts,
    DateTimeOffset? NextRefundAt,
    string? LastError,
    Money PayAtBranch);

/// <summary>
/// <c>GET /api/orders/{id}/deposit</c>, for staff who can see the order. The Payments module
/// serves it, so the staff order answers do not change.
/// </summary>
public static class OrderDepositEndpoints
{
    public static RouteGroupBuilder MapOrderDeposits(this RouteGroupBuilder api)
    {
        api.MapGet("/orders/{id:int}/deposit", GetAsync)
            .WithTags("Orders")
            .WithName("GetOrderDeposit")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>The order's deposit; 404 for an order without one, or one the user cannot see.</summary>
    private static async Task<Results<Ok<OrderDepositResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, ClaimsPrincipal user, HttpResponse response, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        var found = await (
            from o in OrderViews.InScope(db, user)
            join b in db.Branches() on o.BranchId equals b.Id
            join p in db.Payments() on o.Id equals p.OrderId
            where o.Id == id
            select new { Payment = p, o.Total, b.TimeZoneId }).AsNoTracking().SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return ApiProblem.NotFound("The deposit");
        }

        var (payment, zone) = (found.Payment, found.TimeZoneId);
        return TypedResults.Ok(new OrderDepositResponse(
            Money.Of(payment.Amount, payment.Currency),
            payment.Status,
            payment.Provider,
            BranchTime.AtBranch(payment.PayBy, zone),
            At(payment.PaidAt, zone),
            At(payment.RefundedAt, zone),
            BranchTime.AtBranch(payment.UpdatedAt ?? payment.CreatedAt, zone),
            payment.RefundAttempts,
            At(payment.NextRefundAt, zone),
            payment.LastError,
            Money.Of(found.Total - payment.Amount, payment.Currency)));
    }

    private static DateTimeOffset? At(DateTimeOffset? instant, string zone) => instant is { } at ? BranchTime.AtBranch(at, zone) : null;
}

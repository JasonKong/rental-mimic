using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>Adds a charge to a returned order. <c>amount</c> is the net amount; the order's tax rate is added.</summary>
public sealed record AddChargeRequest(ChargeType Type, string Description, decimal Amount, int? AssetId = null);

public sealed class AddChargeRequestValidator : AbstractValidator<AddChargeRequest>
{
    public AddChargeRequestValidator()
    {
        RuleFor(c => c.Type).IsInEnum();
        RuleFor(c => c.Description).NotEmpty().Must(d => d is null || d.Trim().Length > 0)
            .WithMessage("Say what the charge is for.");
        RuleFor(c => c.Description).MaximumLength(OrderChargeConfiguration.MaxDescriptionLength)
            .WithMessage($"Use at most {OrderChargeConfiguration.MaxDescriptionLength} characters.");
        RuleFor(c => c.Amount)
            .GreaterThan(0m).WithMessage("The amount must be more than 0.")
            .LessThanOrEqualTo(SettlementCalculator.MaxCharge).WithMessage($"The amount can be at most {SettlementCalculator.MaxCharge:0}.")
            .Must(a => decimal.Round(a, 2) == a).WithMessage("Use at most two decimal places.");
    }
}

/// <summary>
/// An order's settlement (M16): <c>GET /api/orders/{id}/settlement</c>, and the changes to it.
/// Each change needs <c>If-Match</c>, writes an event in its own transaction and gives the order a
/// new version, as an order action does, and answers with the settlement.
/// </summary>
public static class SettlementEndpoints
{
    public static RouteGroupBuilder MapSettlement(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/orders").WithTags("Orders");
        orders.MapGet("/{id:int}/settlement", GetAsync)
            .WithName("GetOrderSettlement")
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapPost("/{id:int}/charges", AddChargeAsync)
            .WithName("AddOrderCharge")
            .WithValidation<AddChargeRequest>()
            .WithIdempotency<AddChargeRequest>()
            .Change();
        orders.MapDelete("/{id:int}/charges/{chargeId:int}", RemoveChargeAsync)
            .WithName("RemoveOrderCharge")
            .Change();
        return api;
    }

    private static RouteHandlerBuilder Change(this RouteHandlerBuilder builder) =>
        builder.WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<Results<Ok<SettlementResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, IAuthorizationService authorization, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await OrderViews.LoadAsync(db, id, authorization, http.User, ct, tracked: false) is not var (order, branch))
        {
            return OrderEndpoints.NotFound();
        }

        ETags.Write(http.Response, order.RowVersion);
        return TypedResults.Ok(await SettlementViews.BuildAsync(db, order, branch, ct));
    }

    /// <summary>
    /// Adds a charge: only to a returned order. A damage charge may name a unit of the order that
    /// came back damaged.
    /// </summary>
    private static Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> AddChargeAsync(
        int id, AddChargeRequest request, SettlementContext context) =>
        context.RunAsync(id, (order, _, now) =>
        {
            if (WrongStatus(order, "Charges can be added to a returned order.") is { } refused)
            {
                return Task.FromResult<IResult?>(refused);
            }

            if (request.AssetId is { } assetId)
            {
                var unit = order.Lines.SelectMany(l => l.Assets).FirstOrDefault(a => a.AssetId == assetId);
                if (request.Type != ChargeType.Damage || unit is not { ReturnCondition: ReturnCondition.Damaged })
                {
                    return Task.FromResult<IResult?>(ApiProblem.Validation(new Dictionary<string, string[]>
                    {
                        ["assetId"] = ["Name a unit of this order that came back damaged, on a damage charge."],
                    }));
                }
            }

            var net = decimal.Round(request.Amount, 2);
            var tax = SettlementCalculator.TaxOf(net, order.TaxRate);
            context.Db.OrderCharges().Add(new OrderCharge
            {
                OrderId = order.Id,
                Type = request.Type,
                Description = request.Description.Trim(),
                AssetId = request.AssetId,
                Net = net,
                TaxRate = order.TaxRate,
                Tax = tax,
                Total = net + tax,
            });
            order.Events.Add(context.Event(
                OrderEventType.ChargeAdded, order, now, new(Amount: Money.Of(net + tax, order.Currency), Detail: request.Description.Trim())));
            return Task.FromResult<IResult?>(null);
        });

    /// <summary>Removes a charge from a returned order.</summary>
    private static Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> RemoveChargeAsync(
        int id, int chargeId, SettlementContext context) =>
        context.RunAsync(id, async (order, _, now) =>
        {
            if (WrongStatus(order, "Charges can be removed from a returned order.") is { } refused)
            {
                return refused;
            }

            var charge = await context.Db.OrderCharges().SingleOrDefaultAsync(c => c.Id == chargeId && c.OrderId == order.Id, context.Ct);
            if (charge is null)
            {
                return ApiProblem.NotFound("The charge");
            }

            context.Db.OrderCharges().Remove(charge);
            order.Events.Add(context.Event(
                OrderEventType.ChargeRemoved, order, now, new(Amount: Money.Of(charge.Total, order.Currency), Detail: charge.Description)));
            return null;
        });

    internal static IResult? WrongStatus(Order order, string detail) =>
        order.Status == OrderStatus.Returned
            ? null
            : ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The order's status does not allow this.", detail);
}

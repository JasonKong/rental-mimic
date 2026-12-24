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
using RentalMimic.Api.Modules.Payments;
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

/// <summary>Takes a payment at the branch, or gives a refund. <c>amount</c> is in the order's currency.</summary>
public sealed record AddPaymentRequest(PaymentKind Kind, PaymentMethod Method, decimal Amount, string? Reference = null);

/// <summary>Money to give back to the card the order's deposit was paid with (M22).</summary>
public sealed record CardReturnRequest(decimal Amount, string? Reference = null);

public sealed class CardReturnRequestValidator : AbstractValidator<CardReturnRequest>
{
    public CardReturnRequestValidator()
    {
        RuleFor(p => p.Amount)
            .GreaterThan(0m).WithMessage("The amount must be more than 0.")
            .Must(a => decimal.Round(a, 2) == a).WithMessage("Use at most two decimal places.");
        RuleFor(p => p.Reference).MaximumLength(OrderPaymentConfiguration.MaxReferenceLength)
            .WithMessage($"Use at most {OrderPaymentConfiguration.MaxReferenceLength} characters.");
    }
}

public sealed class AddPaymentRequestValidator : AbstractValidator<AddPaymentRequest>
{
    public AddPaymentRequestValidator()
    {
        RuleFor(p => p.Kind).IsInEnum();
        RuleFor(p => p.Method).IsInEnum()
            .NotEqual(PaymentMethod.Online).WithMessage("Money goes back to the card from the deposit, not as a payment at the branch.");
        RuleFor(p => p.Amount)
            .GreaterThan(0m).WithMessage("The amount must be more than 0.")
            .LessThanOrEqualTo(SettlementCalculator.MaxCharge * 10).WithMessage("The amount is too large.")
            .Must(a => decimal.Round(a, 2) == a).WithMessage("Use at most two decimal places.");
        RuleFor(p => p.Reference).MaximumLength(OrderPaymentConfiguration.MaxReferenceLength)
            .WithMessage($"Use at most {OrderPaymentConfiguration.MaxReferenceLength} characters.");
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
        orders.MapPost("/{id:int}/payments", AddPaymentAsync)
            .WithName("AddOrderPayment")
            .WithValidation<AddPaymentRequest>()
            .WithIdempotency<AddPaymentRequest>()
            .Change();
        orders.MapPost("/{id:int}/card-returns", ReturnToCardAsync)
            .WithName("ReturnDepositToCard")
            .WithValidation<CardReturnRequest>()
            .WithIdempotency<CardReturnRequest>()
            .Change()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        orders.MapGet("/{id:int}/invoice", GetInvoiceAsync)
            .WithName("GetOrderInvoice")
            .ProducesProblem(StatusCodes.Status404NotFound);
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
        return TypedResults.Ok(await SettlementViews.BuildAsync(
            db, order, branch, await authorization.IsAllowedAsync(http.User, branch.Ref, Policies.ManageBranch), ct));
    }

    /// <summary>The order's invoice; 404 for an order without one, or one the user cannot see.</summary>
    private static async Task<Results<Ok<InvoiceResponse>, ProblemHttpResult>> GetInvoiceAsync(
        int id, AppDbContext db, IAuthorizationService authorization, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await OrderViews.LoadAsync(db, id, authorization, http.User, ct, tracked: false) is not var (_, branch))
        {
            return OrderEndpoints.NotFound();
        }

        return await InvoiceViews.ForOrderAsync(db, id, branch.TimeZoneId, ct) is { } invoice
            ? TypedResults.Ok(invoice)
            : InvoiceViews.NotFound();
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

    /// <summary>
    /// Takes a payment or gives a refund, while the order is on rent or returned, or on a closed
    /// one that a credit note (M21) or a debit note (M22) left unsettled. A payment is at
    /// most the balance, and only while the customer owes money; a refund is at most what the
    /// branch owes, and only while it owes. So an order is never overpaid and money is never given
    /// back that was not paid.
    /// </summary>
    private static Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> AddPaymentAsync(
        int id, AddPaymentRequest request, SettlementContext context) =>
        context.RunAsync(id, async (order, _, now) =>
        {
            var figures = await SettlementViews.FiguresAsync(context.Db, order, context.Ct);
            var balance = figures.Balance;
            var closedAndUnsettled = order.Status == OrderStatus.Closed
                && (request.Kind == PaymentKind.Refund ? balance < 0m : balance > 0m);
            if (order.Status is not (OrderStatus.OnRent or OrderStatus.Returned) && !closedAndUnsettled)
            {
                return ApiProblem.Conflict(
                    ErrorCodes.InvalidTransition, "The order's status does not allow this.",
                    "Money is taken or given back while an order is on rent or returned, or on a closed order that a credit or debit note left unsettled.");
            }

            var amount = decimal.Round(request.Amount, 2);
            var isPayment = request.Kind == PaymentKind.Payment;
            var most = isPayment ? SettlementCalculator.MaxPayment(balance) : SettlementCalculator.MaxRefund(balance);
            if (amount > most)
            {
                var message = most == 0m
                    ? isPayment ? "Nothing is owed on this order." : "The branch owes nothing on this order."
                    : $"The most that can be {(isPayment ? "taken" : "given back")} is {Amounts.Format(most)}.";
                return ApiProblem.Validation(new Dictionary<string, string[]> { ["amount"] = [message] });
            }

            var reference = string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim();
            context.Db.OrderPayments().Add(new OrderPayment
            {
                OrderId = order.Id,
                Kind = request.Kind,
                Method = request.Method,
                Amount = amount,
                Reference = reference,
                At = now,
                TakenBy = context.UserId,
            });
            order.Events.Add(context.Event(
                isPayment ? OrderEventType.PaymentTaken : OrderEventType.RefundGiven,
                order,
                now,
                new(Amount: Money.Of(amount, order.Currency), Detail: reference is null ? request.Method.ToString() : $"{request.Method}, {reference}")));
            return null;
        });

    /// <summary>
    /// Gives money the branch owes back to the card the online deposit was paid with (M22), at most
    /// what is left of that deposit. Only a region manager or an admin may. The provider is asked
    /// with a key made of the order's version, so a request repeated after a failure refunds once.
    /// </summary>
    private static Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> ReturnToCardAsync(
        int id, CardReturnRequest request, SettlementContext context, PaymentGateways gateways,
        IAuthorizationService authorization, IHttpContextAccessor accessor) =>
        context.RunAsync(id, async (order, branch, now) =>
        {
            if (!await authorization.IsAllowedAsync(accessor.HttpContext!.User, branch.Ref, Policies.ManageBranch))
            {
                return ApiProblem.Forbidden("Only a region manager or an admin can return money to a card.");
            }

            var deposit = await context.Db.Payments().SingleOrDefaultAsync(p => p.OrderId == order.Id, context.Ct);
            var figures = await SettlementViews.FiguresAsync(context.Db, order, context.Ct);
            var most = SettlementViews.Returnable(figures.Balance, deposit);
            if (deposit is null || most == 0m || order.Status is not (OrderStatus.OnRent or OrderStatus.Returned or OrderStatus.Closed))
            {
                return ApiProblem.Conflict(
                    ErrorCodes.InvalidTransition, "The order's status does not allow this.",
                    "Money goes back to a card when the branch owes it and the order's online deposit has some left.");
            }

            var amount = decimal.Round(request.Amount, 2);
            if (amount > most)
            {
                return ApiProblem.Validation("amount", $"The most that can be returned to the card is {Amounts.Format(most)}.");
            }

            var reference = string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim();
            context.Db.OrderPayments().Add(new OrderPayment
            {
                OrderId = order.Id,
                Kind = PaymentKind.Refund,
                Method = PaymentMethod.Online,
                Amount = amount,
                Reference = reference,
                At = now,
                TakenBy = context.UserId,
            });
            order.Events.Add(context.Event(
                OrderEventType.RefundGiven,
                order,
                now,
                new(Amount: Money.Of(amount, order.Currency), Detail: reference is null ? nameof(PaymentMethod.Online) : $"{PaymentMethod.Online}, {reference}")));

            // Saved before the provider is asked, so its webhook cannot read the deposit as it was.
            deposit.ReturnedToCard += amount;
            await context.Db.SaveChangesAsync(context.Ct);
            try
            {
                var key = $"return-{order.Id}-{Convert.ToHexString(order.RowVersion)}";
                var result = await gateways.For(deposit.Provider).RefundAsync(deposit.PaymentIntentId!, key, context.Ct, amount);
                return result.Status is "succeeded" or "pending" or "requires_action" ? null : Refused();
            }
            catch (PaymentGatewayException)
            {
                return Refused();
            }
        });

    private static ProblemHttpResult Refused() => ApiProblem.Conflict(
        ErrorCodes.Conflict, "The payment provider did not take the refund.", "Nothing was recorded. Try again, or give the money back at the branch.");

    internal static IResult? WrongStatus(Order order, string detail) =>
        order.Status == OrderStatus.Returned
            ? null
            : ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The order's status does not allow this.", detail);
}

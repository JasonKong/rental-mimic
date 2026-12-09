using FluentValidation;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>Why an order is closed with money still owed (M16).</summary>
public sealed record WriteOffRequest(string Reason);

/// <summary>
/// Closes a returned order. Without a body the balance must be zero; <c>writeOff</c> closes an
/// order that still owes money, for people who may write it off.
/// </summary>
public sealed record CloseOrderRequest(WriteOffRequest? WriteOff = null);

public sealed class CloseOrderRequestValidator : AbstractValidator<CloseOrderRequest>
{
    public const int MaxReasonLength = 200;

    public CloseOrderRequestValidator() =>
        RuleFor(c => c.WriteOff!.Reason).NotEmpty().Must(r => r is null || r.Trim().Length > 0)
            .WithMessage("Say why the balance is written off.").MaximumLength(MaxReasonLength)
            .WithMessage($"Use at most {MaxReasonLength} characters.").When(c => c.WriteOff is not null);
}

/// <summary>
/// What closing an order asks of the Billing module (M16): to settle it. The Orders module defines
/// the port and Billing implements it, so Orders does not call Billing.
/// </summary>
internal interface IOrderSettlement
{
    /// <summary>
    /// Checks the balance and, when the order can be closed, adds its invoice (and the write-off's
    /// event) to the unit of work. A problem, not null, when it cannot: 409 <c>UNSETTLED</c> while
    /// money is owed either way, 403 for a write-off by someone who may not, or a field error.
    /// </summary>
    Task<IResult?> SettleAsync(Order order, OrderBranchInfo branch, string? writeOffReason, DateTimeOffset now, CancellationToken ct);
}

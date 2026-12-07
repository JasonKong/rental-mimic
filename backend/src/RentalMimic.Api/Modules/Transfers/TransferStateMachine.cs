using System.Globalization;

namespace RentalMimic.Api.Modules.Transfers;

public enum TransferAction
{
    Dispatch,
    Receive,
    Cancel,
}

/// <summary>The outcome of an action: the status it leads to, or why it is refused.</summary>
public abstract record TransferTransition
{
    private TransferTransition()
    {
    }

    public sealed record Allowed(TransferStatus To) : TransferTransition;

    /// <summary>Refused: 409 <c>INVALID_TRANSITION</c> with <paramref name="Reason"/> as its detail.</summary>
    public sealed record Refused(string Reason) : TransferTransition;
}

/// <summary>
/// The transfer rules of the design's M8 section. Pure: no database, no clock; the caller passes
/// today and the dispatch date, both at the source branch.
/// </summary>
public static class TransferStateMachine
{
    public static TransferTransition Decide(TransferStatus status, TransferAction action, DateOnly today, DateOnly dispatchDate) =>
        (status, action) switch
        {
            (TransferStatus.Requested, TransferAction.Dispatch) => today >= dispatchDate
                ? new TransferTransition.Allowed(TransferStatus.InTransit)
                : new TransferTransition.Refused($"The transfer can be dispatched from {Format(dispatchDate)}."),
            (TransferStatus.Requested, TransferAction.Cancel) => new TransferTransition.Allowed(TransferStatus.Cancelled),
            (TransferStatus.InTransit, TransferAction.Receive) => new TransferTransition.Allowed(TransferStatus.Received),
            _ => new TransferTransition.Refused($"{Describe(status)} cannot be {Past(action)}."),
        };

    /// <summary>The actions <see cref="Decide"/> allows now, in the order of <see cref="TransferAction"/>.</summary>
    public static IReadOnlyList<TransferAction> AllowedActions(TransferStatus status, DateOnly today, DateOnly dispatchDate) =>
        [.. Enum.GetValues<TransferAction>().Where(action => Decide(status, action, today, dispatchDate) is TransferTransition.Allowed)];

    public static string Describe(TransferStatus status) => status switch
    {
        TransferStatus.Requested => "A requested transfer",
        TransferStatus.InTransit => "A transfer in transit",
        TransferStatus.Received => "A received transfer",
        TransferStatus.Cancelled => "A cancelled transfer",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    private static string Past(TransferAction action) => action switch
    {
        TransferAction.Dispatch => "dispatched",
        TransferAction.Receive => "received",
        TransferAction.Cancel => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static string Format(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}

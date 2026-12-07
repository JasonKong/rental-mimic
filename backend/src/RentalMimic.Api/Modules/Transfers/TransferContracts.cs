using FluentValidation;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Transfers;

/// <summary>
/// A transfer to plan. <c>dispatchAt</c> is on the source branch's clock and <c>arriveAt</c> on the
/// destination's, in whole minutes without an offset.
/// </summary>
public sealed record CreateTransferRequest(
    int FromBranchId, int ToBranchId, DateTime DispatchAt, DateTime ArriveAt, IReadOnlyList<int> AssetIds, string? Note = null);

/// <summary>Cancels a requested transfer, with an optional reason.</summary>
public sealed record CancelTransferRequest(string? Reason = null);

/// <summary>Which way a branch's transfers go: out of it or into it.</summary>
public enum TransferDirection
{
    Out,
    In,
}

public static class TransferRules
{
    public const int MaxUnits = 20;

    /// <summary>The latest arrival, in days after the dispatch.</summary>
    public const int MaxDaysInTransit = 30;

    public const int MaxNoteLength = TransferConfiguration.MaxNoteLength;

    public static string? NoteOf(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();
}

public sealed class CreateTransferRequestValidator : AbstractValidator<CreateTransferRequest>
{
    public CreateTransferRequestValidator()
    {
        RuleFor(t => t.FromBranchId).GreaterThan(0).WithMessage("Choose the branch the units leave.");
        RuleFor(t => t.ToBranchId).Cascade(CascadeMode.Stop)
            .GreaterThan(0).WithMessage("Choose the branch the units go to.")
            .NotEqual(t => t.FromBranchId).WithMessage("Choose another branch than the one the units leave.");
        RuleFor(t => t.DispatchAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage);
        RuleFor(t => t.ArriveAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage);
        RuleFor(t => t.AssetIds).Must(ids => ids.Count is >= 1 and <= TransferRules.MaxUnits)
            .WithMessage($"Send 1 to {TransferRules.MaxUnits} units.");
        RuleForEach(t => t.AssetIds).GreaterThan(0).WithMessage("Choose a unit.");
        RuleFor(t => t.AssetIds).Custom((ids, context) =>
        {
            var seen = new HashSet<int>();
            for (var i = 0; i < ids.Count; i++)
            {
                if (ids[i] > 0 && !seen.Add(ids[i]))
                {
                    context.AddFailure($"AssetIds[{i}]", "This unit is already listed.");
                }
            }
        });
        RuleFor(t => t.Note).MaximumLength(TransferRules.MaxNoteLength).WithMessage($"Use at most {TransferRules.MaxNoteLength} characters.");
    }
}

public sealed class CancelTransferRequestValidator : AbstractValidator<CancelTransferRequest>
{
    public CancelTransferRequestValidator() =>
        RuleFor(c => c.Reason).MaximumLength(TransferRules.MaxNoteLength).WithMessage($"Use at most {TransferRules.MaxNoteLength} characters.");
}

public sealed record TransferBranch(int Id, string Code, string Name, string TimeZoneId);

public sealed record TransferUnit(int AssetId, string AssetTag, int ProductId, string Sku, string ProductName, AssetStatus Status);

/// <summary>Who recorded an action.</summary>
public sealed record TransferPerson(int Id, string Name);

/// <summary>
/// A transfer. Planned and actual times are instants at their branch's offset: the dispatch at the
/// source's, the arrival and the receipt at the destination's. <c>allowedActions</c> are the
/// actions its status allows that the user may take.
/// </summary>
public sealed record TransferResponse(
    int Id,
    string Number,
    TransferStatus Status,
    TransferBranch From,
    TransferBranch To,
    DateTimeOffset DispatchAt,
    DateTimeOffset ArriveAt,
    DateTimeOffset? DispatchedAt,
    TransferPerson? DispatchedBy,
    DateTimeOffset? ReceivedAt,
    TransferPerson? ReceivedBy,
    DateTimeOffset? CancelledAt,
    TransferPerson? CancelledBy,
    string? CancelReason,
    string? Note,
    IReadOnlyList<TransferUnit> Units,
    IReadOnlyList<TransferAction> AllowedActions,
    string Version);

/// <summary>A transfer in a list, with its number of units.</summary>
public sealed record TransferSummary(
    int Id,
    string Number,
    TransferStatus Status,
    TransferBranch From,
    TransferBranch To,
    DateTimeOffset DispatchAt,
    DateTimeOffset ArriveAt,
    int Units);

/// <summary>
/// The live booking that keeps a unit from going at the dispatch time. <c>blockedUntil</c> is null
/// for another transfer's booking, which lasts until its units are received.
/// </summary>
public sealed record TransferBlocker(BookingKind Kind, DateTimeOffset StartAt, DateTimeOffset? BlockedUntil);

/// <summary>A unit that a transfer could take, or the booking that stops it.</summary>
public sealed record TransferCandidate(int AssetId, string AssetTag, AssetStatus Status, bool CanGo, TransferBlocker? BlockedBy);

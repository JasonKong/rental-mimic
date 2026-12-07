using RentalMimic.Api.Modules.Transfers;

namespace RentalMimic.Api.Seed;

/// <summary>
/// One transfer that every region with two branches or more gets, from its first branch by code to
/// its second. Days count from the day the seed runs at the source and move to the nearest open day,
/// as an order's do: the dispatch an hour after the source opens, the arrival an hour before the
/// destination closes.
/// </summary>
/// <param name="Units">How many units of one product go.</param>
public sealed record TransferSeed(TransferStatus Status, int DispatchDay, int ArriveDay, int Units, string? Note = null, string? Reason = null);

/// <summary>
/// A transfer in each status in every region (M8), so the transfer list and page, and both branches'
/// boards, have something to show on the day the seed runs: one received last week, one in transit
/// to arrive tomorrow, one requested to go today, and one cancelled.
/// </summary>
public static class TransferSeedData
{
    public static readonly IReadOnlyList<TransferSeed> Transfers =
    [
        new(TransferStatus.Received, -7, -6, 2, Note: "Extra units for the busy season"),
        new(TransferStatus.InTransit, -1, 1, 1, Note: "Swap for a unit in for repair"),
        new(TransferStatus.Requested, 0, 1, 2),
        new(TransferStatus.Cancelled, 5, 6, 1, Reason: "The job they were for was postponed"),
    ];
}

namespace RentalMimic.Api.Modules.Availability;

/// <summary>
/// A free unit that allocation may take, with its live bookings on either side of the period:
/// <paramref name="PreviousEnd"/> is the latest <c>BlockedUntil</c> at or before the period's start,
/// and <paramref name="NextStart"/> the earliest <c>StartAt</c> at or after the period's
/// <c>BlockedUntil</c>; each is null when there is no such booking.
/// </summary>
public sealed record BestFitCandidate(int AssetId, string AssetTag, DateTimeOffset? PreviousEnd, DateTimeOffset? NextStart)
{
    /// <summary>A unit the caller prefers, such as one its order had before an edit; preferred units come first.</summary>
    public bool Preferred { get; init; }
}

/// <summary>
/// The free time around a period on one unit, from <paramref name="Start"/> to
/// <paramref name="End"/>; without end when <paramref name="End"/> is null.
/// </summary>
public readonly record struct FreeStretch(DateTimeOffset Start, DateTimeOffset? End);

/// <summary>
/// Best-fit allocation, the design's M8 change to rule 7 of M3: which free unit to take first, so
/// that long free stretches stay intact. Pure: no database, no clock; the caller passes now.
/// </summary>
public static class BestFit
{
    /// <summary>
    /// The free stretch around a period that starts at <paramref name="startAt"/>. It starts at the
    /// end of the unit's previous live booking, turnaround included, or at <paramref name="now"/>
    /// when there is none or it ended earlier, but no later than the period's start, for a period
    /// that began before now. It ends at the start of the next live booking, or never.
    /// </summary>
    public static FreeStretch StretchOf(BestFitCandidate candidate, DateTimeOffset startAt, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var start = candidate.PreviousEnd is { } previousEnd && previousEnd > now ? previousEnd : now;
        return new FreeStretch(start < startAt ? start : startAt, candidate.NextStart);
    }

    /// <summary>
    /// Ranks the free units for a period from <paramref name="startAt"/> that blocks a unit until
    /// <paramref name="blockedUntil"/>, best first: the preferred units, then the unit whose free
    /// stretch around the period is shortest. A stretch without end comes after every stretch with
    /// one, and among those the one with the shortest lead (from the stretch's start to the
    /// period's) comes first. The asset tag, compared ordinally, breaks ties.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The period does not end after it starts, an asset is given twice, or a candidate's
    /// neighbouring booking reaches into the period, so the unit is not free.
    /// </exception>
    public static IReadOnlyList<BestFitCandidate> Rank(
        DateTimeOffset startAt, DateTimeOffset blockedUntil, DateTimeOffset now, IEnumerable<BestFitCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (!BookingOverlap.IsPeriod(startAt, blockedUntil))
        {
            throw new ArgumentException("The period must end after it starts.", nameof(blockedUntil));
        }

        var list = candidates.ToList();
        if (list.Select(c => c.AssetId).Distinct().Count() != list.Count)
        {
            throw new ArgumentException("Each asset can be ranked only once.", nameof(candidates));
        }

        if (list.FirstOrDefault(c => c.PreviousEnd > startAt || c.NextStart < blockedUntil) is { } busy)
        {
            throw new ArgumentException($"{busy.AssetTag} has a booking in the period, so it is not free.", nameof(candidates));
        }

        return
        [
            .. list
                .Select(candidate => (candidate, stretch: StretchOf(candidate, startAt, now)))
                .OrderBy(c => c.candidate.Preferred ? 0 : 1)
                .ThenBy(c => c.stretch.End is null ? 1 : 0)
                .ThenBy(c => c.stretch.End is { } end ? end - c.stretch.Start : startAt - c.stretch.Start)
                .ThenBy(c => c.candidate.AssetTag, StringComparer.Ordinal)
                .Select(c => c.candidate),
        ];
    }
}

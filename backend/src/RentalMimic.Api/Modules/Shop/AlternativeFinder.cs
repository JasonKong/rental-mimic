namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// Something that could be offered instead of a choice that is not free: the same product at a
/// branch, with the pickup moved by <see cref="ShiftDays"/> days (0 for the same dates at another
/// branch), and how many units are free then.
/// </summary>
public sealed record AlternativeCandidate(string Branch, string BranchName, int ShiftDays, PublicAvailabilityBand Band);

/// <summary>
/// Picks the alternatives to offer from the candidates it is given (M18). Pure: no database, no
/// clock; the bands are data. A candidate that is not free is never offered; the rest are ordered
/// by how far the pickup moves (days, whichever way), then by branch name, then the earlier pickup
/// first, and at most <see cref="MaxOffered"/> are kept.
/// </summary>
public static class AlternativeFinder
{
    public const int MaxOffered = 5;

    public static IReadOnlyList<AlternativeCandidate> Choose(IEnumerable<AlternativeCandidate> candidates, int max = MaxOffered) =>
        [.. candidates
            .Where(c => c.Band != PublicAvailabilityBand.None)
            .OrderBy(c => Math.Abs(c.ShiftDays))
            .ThenBy(c => c.BranchName, StringComparer.Ordinal)
            .ThenBy(c => c.Branch, StringComparer.Ordinal)
            .ThenBy(c => c.ShiftDays)
            .Take(max)];
}

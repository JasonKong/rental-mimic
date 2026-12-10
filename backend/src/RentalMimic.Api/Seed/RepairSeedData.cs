using Bogus;

namespace RentalMimic.Api.Seed;

/// <summary>
/// A history for the seeded units (M20), worked out from the asset tag alone so every run gives
/// the same: about one in twenty in-service units was repaired some time in the last four months,
/// and most units of a product with a service schedule were serviced, some recently and some long
/// enough ago to be due, so the Service due tab shows a mix. Services end at least 75 days ago,
/// before the seeded orders begin.
/// </summary>
public static class RepairSeedData
{
    /// <summary>A repair that is over: opened this many days ago, closed <c>DaysOut</c> days later, with its cost if it has one.</summary>
    public sealed record ClosedRepairSeed(int OpenedDaysAgo, int DaysOut, decimal? Cost, string Description, string? ClosingNote);

    /// <summary>The seeded services end at least this many days before the day the seed runs.</summary>
    public const int NewestServiceDaysAgo = 75;

    private static readonly string[] Descriptions =
    [
        "Hydraulic leak", "Flat battery", "Engine fault", "Damaged track", "Broken control lever", "Tyre puncture",
    ];

    private static readonly string[] Notes = ["New seal fitted", "Part replaced", "Cleaned and tested", "Adjusted and tested"];

    /// <summary>The unit's repair history, or null for a unit that was not repaired.</summary>
    public static ClosedRepairSeed? ClosedRepairOf(string assetTag)
    {
        var random = RandomFor(assetTag, 1);
        if (random.Number(1, 100) > 5)
        {
            return null;
        }

        return new ClosedRepairSeed(
            random.Number(10, 120),
            random.Number(1, 9),
            random.Number(1, 5) == 1 ? null : random.Number(8, 180) * 5m,
            random.ArrayElement(Descriptions),
            random.ArrayElement(Notes));
    }

    /// <summary>How many days ago the unit's last service ended, or null for a unit never serviced.</summary>
    public static int? DaysSinceServiceOf(string assetTag, int intervalDays)
    {
        var random = RandomFor(assetTag, 2);
        if (random.Number(1, 100) > 75)
        {
            return null;
        }

        return random.Number(NewestServiceDaysAgo, Math.Max(NewestServiceDaysAgo + 1, intervalDays * 5 / 4));
    }

    private static Randomizer RandomFor(string assetTag, int salt)
    {
        var hash = 17;
        foreach (var c in assetTag)
        {
            hash = unchecked((hash * 31) + c);
        }

        return new Randomizer(unchecked(CatalogueSeedData.RandomSeed + (hash * 7) + salt));
    }
}

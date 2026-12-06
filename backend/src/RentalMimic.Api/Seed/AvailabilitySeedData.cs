using Bogus;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Seed;

/// <summary>
/// Maintenance blocks for about one in-service asset in twenty, so the availability calendar and
/// timeline have something to show. Each runs from 08:00 on its first day to 17:00 on its last, in
/// the branch's time, starting one to 28 days after the day the seed runs.
/// </summary>
public static class AvailabilitySeedData
{
    public sealed record MaintenanceSeed(string AssetTag, int DaysAhead, int Days, string Note);

    public static readonly TimeOnly StartsAt = new(8, 0);

    public static readonly TimeOnly EndsAt = new(17, 0);

    private static readonly string[] Notes =
    [
        "Annual service", "250-hour service", "Safety inspection", "Hydraulic hose replacement",
        "Tyre replacement", "Battery replacement", "Load test", "Paint touch-up",
    ];

    public static readonly IReadOnlyList<MaintenanceSeed> Maintenance = Generate();

    private static List<MaintenanceSeed> Generate()
    {
        var random = new Randomizer(CatalogueSeedData.RandomSeed + 1);
        var blocks = new List<MaintenanceSeed>();
        foreach (var asset in CatalogueSeedData.Assets.Where(a => a.Status == AssetStatus.InService))
        {
            if (random.Number(1, 20) == 1)
            {
                blocks.Add(new MaintenanceSeed(asset.AssetTag, random.Number(1, 28), random.Number(1, 3), random.ArrayElement(Notes)));
            }
        }

        return blocks;
    }
}

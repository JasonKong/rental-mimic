namespace RentalMimic.Api.Modules.Availability;

/// <summary>One live booking of a unit: when it starts and until when it blocks the unit.</summary>
public sealed record UnitBooking(int AssetId, DateTimeOffset StartAt, DateTimeOffset BlockedUntil);

/// <summary>
/// How many units are free for a period, worked out from the units and their bookings already read
/// (M18), so many periods can be tried against one read. Pure: no database, no clock. A unit is
/// free when none of its bookings conflicts with the period plus the product's turnaround
/// (<see cref="BookingOverlap.Conflicts"/>), as M3's availability counts it.
/// </summary>
public static class ShiftedAvailability
{
    public static int Free(
        IReadOnlyCollection<int> unitIds, IReadOnlyCollection<UnitBooking> bookings, DateTimeOffset start, DateTimeOffset end, int turnaroundMinutes)
    {
        var blockedUntil = BookingOverlap.BlockedUntil(end, turnaroundMinutes);
        var busy = bookings
            .Where(b => BookingOverlap.Conflicts(start, blockedUntil, b.StartAt, b.BlockedUntil))
            .Select(b => b.AssetId)
            .ToHashSet();
        return unitIds.Count(id => !busy.Contains(id));
    }
}

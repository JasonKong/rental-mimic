namespace RentalMimic.Api.Modules.Availability;

/// <summary>
/// When two bookings of one asset clash. Pure: no database, no clock. The numbers are the rules
/// of the design's M3 section.
/// </summary>
public static class BookingOverlap
{
    /// <summary>Rule 1: a period is half-open, <c>[start, end)</c>, so it must end after it starts.</summary>
    public static bool IsPeriod(DateTimeOffset start, DateTimeOffset end) => end > start;

    /// <summary>Rule 2: the asset stays blocked for the product's turnaround after the period ends.</summary>
    public static DateTimeOffset BlockedUntil(DateTimeOffset end, int turnaroundMinutes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(turnaroundMinutes);
        return end.AddMinutes(turnaroundMinutes);
    }

    /// <summary>
    /// Rules 1 and 2: two bookings of the same asset conflict when each starts before the other is
    /// free again. Touching periods without turnaround do not conflict.
    /// </summary>
    public static bool Conflicts(
        DateTimeOffset aStart, DateTimeOffset aBlockedUntil, DateTimeOffset bStart, DateTimeOffset bBlockedUntil) =>
        aStart < bBlockedUntil && bStart < aBlockedUntil;

    /// <summary>
    /// Rule 3: a booking counts while it is active and, for a hold, until it expires. An expired
    /// hold stops counting at once, before the background service marks it released.
    /// </summary>
    public static bool IsLive(BookingStatus status, DateTimeOffset? expiresAt, DateTimeOffset now) =>
        status == BookingStatus.Active && (expiresAt is null || expiresAt > now);
}

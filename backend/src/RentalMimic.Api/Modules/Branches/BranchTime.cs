namespace RentalMimic.Api.Modules.Branches;

/// <summary>
/// Branch-local date-times and the instants they name. Requests carry the branch's wall-clock time
/// without an offset; the database keeps instants. Pure apart from the time zone data.
/// </summary>
public static class BranchTime
{
    /// <summary>A date-time as a request sends it: no offset, no "Z", in whole minutes.</summary>
    public static bool IsLocalMinute(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified && value.Second == 0 && value.Millisecond == 0 && value.Microsecond == 0;

    /// <summary>
    /// The instant a branch-local date-time names, with the branch's offset at that instant. Null
    /// for a time the clocks skip when daylight saving starts. A time repeated when it ends is the
    /// earlier of the two instants, so a booking never starts later than the customer was told.
    /// </summary>
    public static DateTimeOffset? ToInstant(DateTime local, string timeZoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var wallClock = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wallClock))
        {
            return null;
        }

        // The larger offset gives the earlier instant.
        var offset = zone.IsAmbiguousTime(wallClock)
            ? zone.GetAmbiguousTimeOffsets(wallClock).Max()
            : zone.GetUtcOffset(wallClock);
        return new DateTimeOffset(wallClock, offset);
    }

    /// <summary>An instant as the branch's clock shows it, with the branch's offset at that instant.</summary>
    public static DateTimeOffset AtBranch(DateTimeOffset instant, string timeZoneId) =>
        TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
}

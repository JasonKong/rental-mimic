namespace RentalMimic.Api.Modules.Availability;

/// <summary>When a unit was last serviced and when it is next due (M19).</summary>
public sealed record ServiceStatus(DateOnly LastService, DateOnly? DueOn)
{
    /// <summary>Days past the due date (negative while it is still to come); null when the unit has no schedule.</summary>
    public int? DaysOverdue(DateOnly today) => DueOn is { } due ? today.DayNumber - due.DayNumber : null;
}

/// <summary>
/// The service schedule of a unit (M19). Pure: no <c>DbContext</c> and no clock; <c>today</c> is an
/// argument of the callers' questions, not of this one.
/// </summary>
public static class ServiceDueCalculator
{
    /// <summary>
    /// The last service is the latest of <paramref name="serviceEnds"/>, the branch-local dates on
    /// which finished services ended, or the day the unit was acquired when there are none. The unit
    /// is due <paramref name="intervalDays"/> days after it; with no interval it is never due.
    /// </summary>
    public static ServiceStatus Of(DateOnly acquiredOn, int? intervalDays, IEnumerable<DateOnly> serviceEnds)
    {
        var last = acquiredOn;
        foreach (var end in serviceEnds)
        {
            if (end > last)
            {
                last = end;
            }
        }

        return new ServiceStatus(last, intervalDays is { } days ? last.AddDays(days) : null);
    }
}

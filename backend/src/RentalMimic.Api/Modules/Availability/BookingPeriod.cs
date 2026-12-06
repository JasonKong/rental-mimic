using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Availability;

/// <summary>Rules 5 and 6 for a period a request gives in branch-local time.</summary>
internal static class BookingPeriod
{
    /// <summary>
    /// Checks that both ends exist at the branch, that the start is neither before the current
    /// minute nor more than <see cref="HoldRules.MaxDaysAhead"/> days ahead, and, when a calendar
    /// is given, that the branch is open at both ends (rule 5; maintenance blocks skip it). Returns
    /// the instants, or the field errors.
    /// </summary>
    public static async Task<((DateTimeOffset StartAt, DateTimeOffset EndAt)? Period, Dictionary<string, string[]> Errors)> CheckAsync(
        int branchId,
        string timeZoneId,
        DateTime localStart,
        DateTime localEnd,
        DateTimeOffset now,
        IBranchCalendar? calendar,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var startAt = BranchTime.ToInstant(localStart, timeZoneId);
        var endAt = BranchTime.ToInstant(localEnd, timeZoneId);
        var thisMinute = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));
        if (startAt is null)
        {
            errors["startAt"] = [HoldRules.SkippedTimeMessage];
        }
        else if (startAt < thisMinute)
        {
            errors["startAt"] = ["Choose a start that is not in the past."];
        }
        else if (startAt > now.AddDays(HoldRules.MaxDaysAhead))
        {
            errors["startAt"] = [$"Choose a start within {HoldRules.MaxDaysAhead} days."];
        }

        if (endAt is null)
        {
            errors["endAt"] = [HoldRules.SkippedTimeMessage];
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        if (calendar is not null)
        {
            var days = await calendar.GetAsync(branchId, DateOnly.FromDateTime(localStart), DateOnly.FromDateTime(localEnd), ct)
                ?? throw new InvalidOperationException($"Branch {branchId} has no calendar.");
            foreach (var (field, message) in OpeningHoursRule.Check(days, localStart, localEnd, "startAt", "endAt"))
            {
                errors[field] = [message];
            }
        }

        return errors.Count > 0 ? (null, errors) : ((startAt!.Value, endAt!.Value), errors);
    }
}

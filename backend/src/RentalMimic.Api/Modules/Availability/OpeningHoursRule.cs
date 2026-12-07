using System.Globalization;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Availability;

/// <summary>
/// Rule 5: holds and order bookings start and end while the branch is open. The days between may
/// be closed: a weekend hire is picked up on Friday and returned on Monday. Maintenance blocks may
/// cover any time. Pure: the days come from the branch calendar.
/// </summary>
public static class OpeningHoursRule
{
    /// <summary>
    /// The problems with a branch-local period, as (field, message): empty when the start is from
    /// opening until before closing on an open day, and the end is from opening up to closing on an
    /// open day. <paramref name="days"/> must cover both dates.
    /// </summary>
    public static IReadOnlyList<(string Field, string Message)> Check(
        IReadOnlyList<CalendarDay> days, DateTime localStart, DateTime localEnd, string startField, string endField)
    {
        var byDate = days.ToDictionary(d => d.Date);
        var problems = new List<(string, string)>();
        if (Problem(byDate, localStart, isStart: true) is { } start)
        {
            problems.Add((startField, start));
        }

        if (Problem(byDate, localEnd, isStart: false) is { } end)
        {
            problems.Add((endField, end));
        }

        return problems;
    }

    /// <summary>
    /// The problem with one end of a period, or null: a start from opening until before closing, or
    /// an end from opening up to closing, on an open day. <paramref name="days"/> must cover its date.
    /// </summary>
    public static string? ProblemAt(IReadOnlyList<CalendarDay> days, DateTime local, bool isStart) =>
        Problem(days.ToDictionary(d => d.Date), local, isStart);

    private static string? Problem(Dictionary<DateOnly, CalendarDay> days, DateTime local, bool isStart)
    {
        var date = DateOnly.FromDateTime(local);
        if (!days.TryGetValue(date, out var day))
        {
            throw new ArgumentException($"The calendar does not cover {date:yyyy-MM-dd}.", nameof(days));
        }

        if (!day.IsOpen)
        {
            return day.ClosureReason is { } reason
                ? $"The branch is closed on {Format(date)} ({reason})."
                : $"The branch is closed on {Format(date)}.";
        }

        var time = TimeOnly.FromDateTime(local);
        var inHours = isStart
            ? time >= day.OpensAt && time < day.ClosesAt
            : time >= day.OpensAt && time <= day.ClosesAt;
        return inHours
            ? null
            : $"The branch is open from {day.OpensAt:HH\\:mm} to {day.ClosesAt:HH\\:mm} on {Format(date)}.";
    }

    private static string Format(DateOnly date) => date.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);
}

using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Branches;

/// <summary>The hours of one weekday, as the API sends and receives them.</summary>
public sealed record DayHours(DayOfWeek DayOfWeek, TimeOnly OpensAt, TimeOnly ClosesAt);

/// <summary>One date at a branch: open with its hours, or closed with the reason if there is one.</summary>
public sealed record CalendarDay(DateOnly Date, bool IsOpen, TimeOnly? OpensAt, TimeOnly? ClosesAt, string? ClosureReason);

/// <summary>Builds a branch's calendar from its weekly hours and closures. Pure: no database, no clock.</summary>
public static class BranchCalendar
{
    public static IReadOnlyList<CalendarDay> Build(
        DateOnly from,
        DateOnly to,
        IEnumerable<DayHours> weeklyHours,
        IEnumerable<(DateOnly Date, string Reason)> closures)
    {
        var hours = weeklyHours.ToDictionary(h => h.DayOfWeek);
        var closed = closures.ToDictionary(c => c.Date, c => c.Reason);
        var days = new List<CalendarDay>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (closed.TryGetValue(date, out var reason))
            {
                days.Add(new CalendarDay(date, false, null, null, reason));
            }
            else if (hours.TryGetValue(date.DayOfWeek, out var day))
            {
                days.Add(new CalendarDay(date, true, day.OpensAt, day.ClosesAt, null));
            }
            else
            {
                days.Add(new CalendarDay(date, false, null, null, null));
            }
        }

        return days;
    }

    /// <summary>Monday first, Sunday last, the way a week is shown.</summary>
    public static int WeekOrder(DayOfWeek day) => ((int)day + 6) % 7;
}

/// <summary>Other modules (availability, orders) ask here whether a branch is open on given dates.</summary>
public interface IBranchCalendar
{
    /// <summary>Every date from <paramref name="from"/> to <paramref name="to"/>, inclusive; null if the branch does not exist.</summary>
    Task<IReadOnlyList<CalendarDay>?> GetAsync(int branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);
}

internal sealed class BranchCalendarService(AppDbContext db) : IBranchCalendar
{
    public async Task<IReadOnlyList<CalendarDay>?> GetAsync(
        int branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (!await db.Branches().AnyAsync(b => b.Id == branchId, cancellationToken))
        {
            return null;
        }

        var hours = await db.OpeningHours()
            .Where(h => h.BranchId == branchId)
            .Select(h => new DayHours(h.DayOfWeek, h.OpensAt, h.ClosesAt))
            .ToListAsync(cancellationToken);
        var closures = await db.Closures()
            .Where(c => c.BranchId == branchId && c.Date >= from && c.Date <= to)
            .Select(c => new { c.Date, c.Reason })
            .ToListAsync(cancellationToken);

        return BranchCalendar.Build(from, to, hours, closures.Select(c => (c.Date, c.Reason)));
    }
}

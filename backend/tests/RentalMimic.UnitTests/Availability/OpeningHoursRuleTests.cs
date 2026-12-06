using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.UnitTests.Availability;

/// <summary>Rule 5 of the design's M3 section.</summary>
public sealed class OpeningHoursRuleTests
{
    // Monday to Thursday 07:00 to 17:00, Friday closed for a stocktake, Saturday 08:00 to 12:00,
    // Sunday closed, Monday again.
    private static readonly IReadOnlyList<CalendarDay> Week = BranchCalendar.Build(
        new DateOnly(2027, 3, 1),
        new DateOnly(2027, 3, 8),
        [
            .. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                .Select(day => new DayHours(day, new TimeOnly(7, 0), new TimeOnly(17, 0))),
            new DayHours(DayOfWeek.Saturday, new TimeOnly(8, 0), new TimeOnly(12, 0)),
        ],
        [(new DateOnly(2027, 3, 5), "Stocktake")]);

    private static IReadOnlyList<(string Field, string Message)> Check(string start, string end) =>
        OpeningHoursRule.Check(Week, DateTime.Parse(start, System.Globalization.CultureInfo.InvariantCulture),
            DateTime.Parse(end, System.Globalization.CultureInfo.InvariantCulture), "startAt", "endAt");

    [Theory]
    [InlineData("2027-03-01T07:00", "2027-03-01T17:00")]
    [InlineData("2027-03-01T16:59", "2027-03-02T07:00")]
    [InlineData("2027-03-06T08:00", "2027-03-08T07:30")]
    [InlineData("2027-03-04T16:00", "2027-03-06T12:00")]
    public void Rule_5_a_period_may_start_and_end_in_opening_hours_with_closed_days_between(string start, string end)
    {
        Assert.Empty(Check(start, end));
    }

    [Theory]
    [InlineData("2027-03-01T06:59", "2027-03-01T12:00", "startAt", "The branch is open from 07:00 to 17:00 on Mon 1 Mar 2027.")]
    [InlineData("2027-03-01T17:00", "2027-03-02T12:00", "startAt", "The branch is open from 07:00 to 17:00 on Mon 1 Mar 2027.")]
    [InlineData("2027-03-01T08:00", "2027-03-01T17:01", "endAt", "The branch is open from 07:00 to 17:00 on Mon 1 Mar 2027.")]
    [InlineData("2027-03-06T07:59", "2027-03-06T11:00", "startAt", "The branch is open from 08:00 to 12:00 on Sat 6 Mar 2027.")]
    [InlineData("2027-03-04T08:00", "2027-03-05T09:00", "endAt", "The branch is closed on Fri 5 Mar 2027 (Stocktake).")]
    [InlineData("2027-03-07T09:00", "2027-03-08T09:00", "startAt", "The branch is closed on Sun 7 Mar 2027.")]
    public void Rule_5_a_start_or_end_outside_opening_hours_is_a_field_error(string start, string end, string field, string message)
    {
        var problem = Assert.Single(Check(start, end));

        Assert.Equal((field, message), problem);
    }

    [Fact]
    public void Rule_5_both_ends_are_checked()
    {
        Assert.Equal(["startAt", "endAt"], Check("2027-03-05T09:00", "2027-03-07T09:00").Select(p => p.Field));
    }

    [Fact]
    public void The_calendar_must_cover_both_dates()
    {
        Assert.Throws<ArgumentException>(() => Check("2027-03-01T09:00", "2027-03-09T09:00"));
    }
}

using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.UnitTests.Branches;

public sealed class BranchCalendarTests
{
    private static readonly DayHours[] Weekdays =
    [
        new(DayOfWeek.Monday, new TimeOnly(7, 0), new TimeOnly(17, 0)),
        new(DayOfWeek.Tuesday, new TimeOnly(7, 0), new TimeOnly(17, 0)),
        new(DayOfWeek.Wednesday, new TimeOnly(7, 0), new TimeOnly(17, 0)),
        new(DayOfWeek.Thursday, new TimeOnly(7, 0), new TimeOnly(17, 0)),
        new(DayOfWeek.Friday, new TimeOnly(7, 0), new TimeOnly(16, 30)),
    ];

    [Fact]
    public void Each_date_takes_the_hours_of_its_weekday()
    {
        // 5 to 8 March 2027: Friday to Monday.
        var days = BranchCalendar.Build(new DateOnly(2027, 3, 5), new DateOnly(2027, 3, 8), Weekdays, []);

        Assert.Equal(
            [
                new CalendarDay(new DateOnly(2027, 3, 5), true, new TimeOnly(7, 0), new TimeOnly(16, 30), null),
                new CalendarDay(new DateOnly(2027, 3, 6), false, null, null, null),
                new CalendarDay(new DateOnly(2027, 3, 7), false, null, null, null),
                new CalendarDay(new DateOnly(2027, 3, 8), true, new TimeOnly(7, 0), new TimeOnly(17, 0), null),
            ],
            days);
    }

    [Fact]
    public void A_closure_wins_over_the_weekly_hours_and_carries_its_reason()
    {
        var days = BranchCalendar.Build(
            new DateOnly(2027, 4, 26), new DateOnly(2027, 4, 26), Weekdays, [(new DateOnly(2027, 4, 26), "Anzac Day")]);

        Assert.Equal([new CalendarDay(new DateOnly(2027, 4, 26), false, null, null, "Anzac Day")], days);
    }

    [Fact]
    public void A_closure_on_a_day_that_is_closed_anyway_still_shows_its_reason()
    {
        var days = BranchCalendar.Build(
            new DateOnly(2027, 3, 6), new DateOnly(2027, 3, 6), Weekdays, [(new DateOnly(2027, 3, 6), "Stocktake")]);

        Assert.Equal("Stocktake", Assert.Single(days).ClosureReason);
    }

    [Fact]
    public void The_range_is_inclusive_and_crosses_month_and_year_ends()
    {
        var days = BranchCalendar.Build(new DateOnly(2027, 12, 30), new DateOnly(2028, 1, 2), Weekdays, []);

        Assert.Equal(
            [new DateOnly(2027, 12, 30), new DateOnly(2027, 12, 31), new DateOnly(2028, 1, 1), new DateOnly(2028, 1, 2)],
            days.Select(d => d.Date));
    }

    [Fact]
    public void An_empty_range_gives_no_days()
    {
        Assert.Empty(BranchCalendar.Build(new DateOnly(2027, 3, 2), new DateOnly(2027, 3, 1), Weekdays, []));
    }

    [Theory]
    [InlineData(DayOfWeek.Monday, 0)]
    [InlineData(DayOfWeek.Saturday, 5)]
    [InlineData(DayOfWeek.Sunday, 6)]
    public void Weeks_start_on_monday(DayOfWeek day, int order)
    {
        Assert.Equal(order, BranchCalendar.WeekOrder(day));
    }
}

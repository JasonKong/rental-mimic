using RentalMimic.Api.Modules.Shop;

namespace RentalMimic.UnitTests.Shop;

/// <summary>The design's M11 rule that a branch's page lists its closures for eight weeks from today at the branch.</summary>
public sealed class PublicBranchDatesTests
{
    [Fact]
    public void The_window_starts_at_today_on_the_branchs_clock_which_may_be_tomorrow_in_utc()
    {
        // 12:00 UTC on 1 March is 1 am on 2 March in Auckland (NZDT, +13) and 11 pm on 1 March in Sydney (AEDT, +11).
        var now = new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal((new DateOnly(2027, 3, 2), new DateOnly(2027, 4, 26)), PublicBranchDates.ClosureWindow(now, "Pacific/Auckland"));
        Assert.Equal((new DateOnly(2027, 3, 1), new DateOnly(2027, 4, 25)), PublicBranchDates.ClosureWindow(now, "Australia/Sydney"));
    }

    [Fact]
    public void The_window_is_eight_whole_weeks_counting_today()
    {
        var (from, to) = PublicBranchDates.ClosureWindow(new DateTimeOffset(2027, 6, 15, 0, 0, 0, TimeSpan.Zero), "Pacific/Auckland");

        Assert.Equal(PublicBranchDates.ClosureWeeks * 7, to.DayNumber - from.DayNumber + 1);
    }

    [Fact]
    public void A_window_across_the_end_of_daylight_saving_still_starts_at_the_branchs_today()
    {
        // NZDT ends at 3 am on 4 April 2027; 13:30 UTC on 3 April is 2:30 am NZDT on 4 April.
        var (from, _) = PublicBranchDates.ClosureWindow(new DateTimeOffset(2027, 4, 3, 13, 30, 0, TimeSpan.Zero), "Pacific/Auckland");

        Assert.Equal(new DateOnly(2027, 4, 4), from);
    }
}

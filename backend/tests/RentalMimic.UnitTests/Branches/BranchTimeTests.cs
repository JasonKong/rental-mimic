using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.UnitTests.Branches;

/// <summary>Rule 6 of the design's M3 section, and the Time conventions.</summary>
public sealed class BranchTimeTests
{
    private const string Auckland = "Pacific/Auckland";
    private const string Sydney = "Australia/Sydney";

    private static DateTime Local(string value) =>
        DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(Auckland, "2027-03-01T08:00", "2027-03-01T08:00:00+13:00")]
    [InlineData(Auckland, "2027-07-01T08:00", "2027-07-01T08:00:00+12:00")]
    [InlineData(Sydney, "2027-03-01T08:00", "2027-03-01T08:00:00+11:00")]
    [InlineData(Sydney, "2027-07-01T08:00", "2027-07-01T08:00:00+10:00")]
    public void Rule_6_a_local_time_takes_the_branch_offset_on_that_date(string zone, string local, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), BranchTime.ToInstant(Local(local), zone));
    }

    [Theory]
    [InlineData(Auckland, "2026-09-27T01:59", "2026-09-27T01:59:00+12:00")]
    [InlineData(Auckland, "2026-09-27T02:00", null)]
    [InlineData(Auckland, "2026-09-27T02:59", null)]
    [InlineData(Auckland, "2026-09-27T03:00", "2026-09-27T03:00:00+13:00")]
    [InlineData(Sydney, "2026-10-04T02:30", null)]
    public void Rule_6_a_time_skipped_when_daylight_saving_starts_does_not_exist(string zone, string local, string? expected)
    {
        DateTimeOffset? instant = expected is null ? null : DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(instant, BranchTime.ToInstant(Local(local), zone));
    }

    [Theory]
    [InlineData(Auckland, "2027-04-04T01:59", "2027-04-03T12:59:00Z")]
    [InlineData(Auckland, "2027-04-04T02:00", "2027-04-03T13:00:00Z")]
    [InlineData(Auckland, "2027-04-04T02:59", "2027-04-03T13:59:00Z")]
    [InlineData(Auckland, "2027-04-04T03:00", "2027-04-03T15:00:00Z")]
    [InlineData(Sydney, "2027-04-04T02:30", "2027-04-03T15:30:00Z")]
    public void Rule_6_a_time_repeated_when_daylight_saving_ends_is_the_earlier_instant(string zone, string local, string utc)
    {
        var instant = BranchTime.ToInstant(Local(local), zone);

        Assert.NotNull(instant);
        Assert.Equal(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), instant.Value);
        Assert.Equal(Local(local), instant.Value.DateTime);
    }

    [Fact]
    public void An_instant_is_shown_with_the_branch_offset()
    {
        var instant = new DateTimeOffset(2027, 3, 1, 19, 0, 0, TimeSpan.Zero);

        Assert.Equal("2027-03-02T08:00:00+13:00", BranchTime.AtBranch(instant, Auckland).ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("2027-03-02T06:00:00+11:00", BranchTime.AtBranch(instant, Sydney).ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Rule_6_requests_send_local_times_in_whole_minutes_without_an_offset()
    {
        Assert.True(BranchTime.IsLocalMinute(new DateTime(2027, 3, 1, 8, 0, 0, DateTimeKind.Unspecified)));
        Assert.False(BranchTime.IsLocalMinute(new DateTime(2027, 3, 1, 8, 0, 30, DateTimeKind.Unspecified)));
        Assert.False(BranchTime.IsLocalMinute(new DateTime(2027, 3, 1, 8, 0, 0, DateTimeKind.Utc)));
        Assert.False(BranchTime.IsLocalMinute(new DateTime(2027, 3, 1, 8, 0, 0, DateTimeKind.Local)));
    }
}

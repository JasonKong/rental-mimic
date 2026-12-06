using RentalMimic.Api.Modules.Availability;

namespace RentalMimic.UnitTests.Availability;

/// <summary>Rules 1 to 3 of the design's M3 section.</summary>
public sealed class BookingOverlapTests
{
    private static readonly DateTimeOffset Day = new(2027, 3, 1, 0, 0, 0, TimeSpan.FromHours(13));

    private static DateTimeOffset At(string time) => Day + TimeSpan.Parse(time, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Booking A and booking B of one asset, each as start, end and turnaround in minutes, and
    /// whether they conflict.
    /// </summary>
    public static TheoryData<string, string, string, int, string, string, int, bool> Pairs() => new()
    {
        { "rule 1: B starts when A ends", "08:00", "10:00", 0, "10:00", "12:00", 0, false },
        { "rule 1: B ends when A starts", "10:00", "12:00", 0, "08:00", "10:00", 0, false },
        { "rule 1: one minute of overlap", "08:00", "10:00", 0, "09:59", "12:00", 0, true },
        { "rule 1: A contains B", "08:00", "17:00", 0, "10:00", "12:00", 0, true },
        { "rule 1: B contains A", "10:00", "12:00", 0, "08:00", "17:00", 0, true },
        { "rule 1: identical periods", "08:00", "10:00", 0, "08:00", "10:00", 0, true },
        { "rule 1: apart", "08:00", "09:00", 0, "11:00", "12:00", 0, false },
        { "rule 2: B starts during A's turnaround", "08:00", "10:00", 30, "10:00", "12:00", 0, true },
        { "rule 2: B starts when A's turnaround ends", "08:00", "10:00", 30, "10:30", "12:00", 0, false },
        { "rule 2: B's turnaround runs into A", "08:00", "10:00", 0, "06:00", "07:45", 30, true },
        { "rule 2: B's turnaround ends when A starts", "08:00", "10:00", 0, "06:00", "07:30", 30, false },
        { "rule 2: both turnarounds, apart", "08:00", "09:00", 60, "10:00", "11:00", 60, false },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Bookings_of_one_asset_conflict_when_each_starts_before_the_other_is_free(
        string rule, string aStart, string aEnd, int aTurnaround, string bStart, string bEnd, int bTurnaround, bool conflict)
    {
        var aBlocked = BookingOverlap.BlockedUntil(At(aEnd), aTurnaround);
        var bBlocked = BookingOverlap.BlockedUntil(At(bEnd), bTurnaround);

        Assert.True(
            conflict == BookingOverlap.Conflicts(At(aStart), aBlocked, At(bStart), bBlocked),
            $"{rule}: expected conflict = {conflict}");
        Assert.True(
            conflict == BookingOverlap.Conflicts(At(bStart), bBlocked, At(aStart), aBlocked),
            $"{rule}: the answer must not depend on the order");
    }

    [Theory]
    [InlineData("10:00", "10:00", false)]
    [InlineData("10:00", "09:00", false)]
    [InlineData("10:00", "10:01", true)]
    public void Rule_1_a_period_must_end_after_it_starts(string start, string end, bool valid)
    {
        Assert.Equal(valid, BookingOverlap.IsPeriod(At(start), At(end)));
    }

    [Fact]
    public void Rule_2_blocked_until_adds_the_turnaround_to_the_end()
    {
        Assert.Equal(At("11:30"), BookingOverlap.BlockedUntil(At("10:00"), 90));
        Assert.Equal(At("10:00"), BookingOverlap.BlockedUntil(At("10:00"), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BookingOverlap.BlockedUntil(At("10:00"), -1));
    }

    [Theory]
    [InlineData(BookingStatus.Active, null, true)]
    [InlineData(BookingStatus.Released, null, false)]
    [InlineData(BookingStatus.Active, 1, true)]
    [InlineData(BookingStatus.Active, 0, false)]
    [InlineData(BookingStatus.Active, -1, false)]
    [InlineData(BookingStatus.Released, 1, false)]
    public void Rule_3_a_booking_is_live_while_active_and_a_hold_until_it_expires(
        BookingStatus status, int? expiresInMinutes, bool live)
    {
        var now = At("10:00");
        DateTimeOffset? expiresAt = expiresInMinutes is { } minutes ? now.AddMinutes(minutes) : null;

        Assert.Equal(live, BookingOverlap.IsLive(status, expiresAt, now));
    }
}

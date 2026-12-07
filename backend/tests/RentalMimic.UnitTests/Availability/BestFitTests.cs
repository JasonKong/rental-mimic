using System.Globalization;
using RentalMimic.Api.Modules.Availability;

namespace RentalMimic.UnitTests.Availability;

/// <summary>
/// Best-fit allocation, the design's M8 change to rule 7 of M3. Now is Monday 1 March 2027 at
/// 09:00 and the period runs on Wednesday from 08:00 to 17:00, blocking the unit until 18:00.
/// </summary>
public sealed class BestFitTests
{
    private static readonly string[] Days = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    private static readonly DateTimeOffset Monday = new(2027, 3, 1, 0, 0, 0, TimeSpan.FromHours(13));
    private static readonly DateTimeOffset Now = At("Mon 09:00");
    private static readonly DateTimeOffset StartAt = At("Wed 08:00");
    private static readonly DateTimeOffset BlockedUntil = At("Wed 18:00");

    /// <summary>A time in the week of the test, such as <c>Tue 17:00</c>.</summary>
    private static DateTimeOffset At(string time)
    {
        var parts = time.Split(' ');
        return Monday.AddDays(Array.IndexOf(Days, parts[0])) + TimeSpan.Parse(parts[1], CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A candidate written as <c>EXC-0001: Tue 17:00 - Thu 08:00</c>: its tag, the end of its
    /// previous booking and the start of its next, <c>...</c> for none. A tag ending in <c>*</c> is preferred.
    /// </summary>
    private static BestFitCandidate Parse(string candidate, int assetId)
    {
        var parts = candidate.Split(": ");
        var (tag, neighbours) = (parts[0], parts[1].Split(" - "));
        return new BestFitCandidate(assetId, tag.TrimEnd('*'), Neighbour(neighbours[0]), Neighbour(neighbours[1]))
        {
            Preferred = tag.EndsWith('*'),
        };

        static DateTimeOffset? Neighbour(string time) => time == "..." ? null : At(time);
    }

    private static string[] RankedTags(params string[] candidates) =>
        [.. BestFit.Rank(StartAt, BlockedUntil, Now, candidates.Select(Parse)).Select(c => c.AssetTag)];

    /// <summary>The rule, the candidates, and their tags best first.</summary>
    public static TheoryData<string, string[], string[]> Rankings() => new()
    {
        {
            "a shorter bounded stretch wins",
            ["EXC-0001: Tue 17:00 - Fri 08:00", "EXC-0002: Tue 17:00 - Thu 08:00"],
            ["EXC-0002", "EXC-0001"]
        },
        {
            "the stretch counts the time on both sides of the period",
            ["EXC-0001: Mon 12:00 - Thu 08:00", "EXC-0002: Tue 17:00 - Fri 08:00"],
            ["EXC-0002", "EXC-0001"]
        },
        {
            "a unit the period fills exactly fits best",
            ["EXC-0001: Tue 17:00 - Thu 08:00", "EXC-0002: Wed 08:00 - Wed 18:00"],
            ["EXC-0002", "EXC-0001"]
        },
        {
            "a stretch with no previous booking starts now",
            ["EXC-0001: ... - Fri 08:00", "EXC-0002: ... - Thu 08:00"],
            ["EXC-0002", "EXC-0001"]
        },
        {
            "a bounded stretch beats one without end, however long",
            ["EXC-0001: Wed 07:00 - ...", "EXC-0002: ... - Sun 12:00"],
            ["EXC-0002", "EXC-0001"]
        },
        {
            "among stretches without end, the shorter lead wins",
            ["EXC-0001: ... - ...", "EXC-0002: Tue 12:00 - ...", "EXC-0003: Mon 12:00 - ..."],
            ["EXC-0002", "EXC-0003", "EXC-0001"]
        },
        {
            "the tag breaks a tie between bounded stretches",
            ["EXC-0002: Tue 17:00 - Thu 08:00", "EXC-0010: Tue 17:00 - Thu 08:00", "EXC-0001: Tue 17:00 - Thu 08:00"],
            ["EXC-0001", "EXC-0002", "EXC-0010"]
        },
        {
            "the tag breaks a tie between stretches without end",
            ["EXC-0003: ... - ...", "EXC-0001: ... - ...", "EXC-0002: ... - ..."],
            ["EXC-0001", "EXC-0002", "EXC-0003"]
        },
        {
            "the tag is compared ordinally",
            ["exc-0001: ... - ...", "EXC-0002: ... - ..."],
            ["EXC-0002", "exc-0001"]
        },
        {
            "a previous booking that ended before now counts from now",
            ["EXC-0001: ... - Thu 09:00", "EXC-0002: Mon 06:00 - Thu 08:00"],
            ["EXC-0002", "EXC-0001"]
        },
        {
            "a previous booking that ended before now counts from now, without end too",
            ["EXC-0001: Mon 06:00 - ...", "EXC-0002: Mon 08:00 - ..."],
            ["EXC-0001", "EXC-0002"]
        },
        {
            "preferred units come first, by best fit among themselves",
            ["EXC-0001: Tue 17:00 - Thu 08:00", "EXC-0002*: ... - ...", "EXC-0003*: Tue 17:00 - ...", "EXC-0004: ... - ..."],
            ["EXC-0003", "EXC-0002", "EXC-0001", "EXC-0004"]
        },
    };

    [Theory]
    [MemberData(nameof(Rankings))]
    public void Allocation_takes_the_preferred_units_then_the_shortest_free_stretch_around_the_period(
        string rule, string[] candidates, string[] expected)
    {
        var ranked = RankedTags(candidates);

        Assert.True(expected.SequenceEqual(ranked), $"{rule}: expected {string.Join(", ", expected)}, got {string.Join(", ", ranked)}");
        Assert.True(
            expected.SequenceEqual(RankedTags([.. candidates.Reverse()])),
            $"{rule}: the ranking must not depend on the order of the candidates");
    }

    /// <summary>The previous booking's end, now, the period's start, and where the stretch starts.</summary>
    [Theory]
    [InlineData("Tue 17:00", "Mon 09:00", "Wed 08:00", "Tue 17:00")]
    [InlineData("Mon 06:00", "Mon 09:00", "Wed 08:00", "Mon 09:00")]
    [InlineData("Mon 09:00", "Mon 09:00", "Wed 08:00", "Mon 09:00")]
    [InlineData(null, "Mon 09:00", "Wed 08:00", "Mon 09:00")]
    [InlineData("Wed 08:00", "Mon 09:00", "Wed 08:00", "Wed 08:00")]
    [InlineData("Mon 06:00", "Wed 08:30", "Wed 08:00", "Wed 08:00")]
    [InlineData(null, "Wed 08:30", "Wed 08:00", "Wed 08:00")]
    public void A_stretch_starts_after_the_previous_booking_or_now_but_no_later_than_the_period(
        string? previousEnd, string now, string startAt, string expected)
    {
        var candidate = new BestFitCandidate(1, "EXC-0001", previousEnd is null ? null : At(previousEnd), At("Thu 08:00"));

        var stretch = BestFit.StretchOf(candidate, At(startAt), At(now));

        Assert.Equal(new FreeStretch(At(expected), At("Thu 08:00")), stretch);
    }

    [Fact]
    public void A_stretch_with_no_next_booking_has_no_end()
    {
        var candidate = new BestFitCandidate(1, "EXC-0001", At("Tue 17:00"), null);

        Assert.Equal(new FreeStretch(At("Tue 17:00"), null), BestFit.StretchOf(candidate, StartAt, Now));
    }

    [Fact]
    public void A_far_next_booking_ranks_like_any_other_without_overflowing()
    {
        var near = new BestFitCandidate(1, "EXC-0001", null, At("Thu 08:00"));
        var far = new BestFitCandidate(2, "EXC-0002", DateTimeOffset.MinValue, TransferBookings.OpenEnd);
        var free = new BestFitCandidate(3, "EXC-0003", null, null);

        Assert.Equal([near, far, free], BestFit.Rank(StartAt, BlockedUntil, Now, [free, far, near]));
    }

    [Fact]
    public void No_candidates_rank_as_none()
    {
        Assert.Empty(BestFit.Rank(StartAt, BlockedUntil, Now, []));
    }

    [Theory]
    [InlineData("Wed 08:01", null)]
    [InlineData(null, "Wed 17:59")]
    [InlineData("Wed 12:00", "Wed 12:00")]
    public void A_unit_with_a_booking_in_the_period_is_not_free_and_is_refused(string? previousEnd, string? nextStart)
    {
        var busy = new BestFitCandidate(1, "EXC-0001", previousEnd is null ? null : At(previousEnd), nextStart is null ? null : At(nextStart));

        var exception = Assert.Throws<ArgumentException>(() => BestFit.Rank(StartAt, BlockedUntil, Now, [busy]));
        Assert.StartsWith("EXC-0001 has a booking in the period", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_asset_given_twice_or_a_period_that_does_not_end_after_it_starts_is_refused()
    {
        var unit = new BestFitCandidate(1, "EXC-0001", null, null);

        Assert.Throws<ArgumentException>(() => BestFit.Rank(StartAt, BlockedUntil, Now, [unit, unit with { AssetTag = "EXC-0002" }]));
        Assert.Throws<ArgumentException>(() => BestFit.Rank(StartAt, StartAt, Now, [unit]));
    }
}

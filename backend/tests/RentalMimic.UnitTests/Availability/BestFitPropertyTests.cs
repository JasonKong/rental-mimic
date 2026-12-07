using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Availability;

namespace RentalMimic.UnitTests.Availability;

/// <summary>
/// The design's M8 property tests for best-fit allocation. Each case is a period near now and one
/// to six units of a product, each with up to three live bookings anywhere from two days before
/// now to four days after, some of them in the period. As allocation does, the free units are
/// those with no booking that conflicts with the period (<see cref="BookingOverlap.Conflicts"/>),
/// and each free unit's neighbours are the latest <c>BlockedUntil</c> at or before the period's
/// start and the earliest <c>StartAt</c> at or after its <c>BlockedUntil</c>. Times are whole half
/// hours, so ties are common. Each property runs 1,000 cases.
/// </summary>
/// <remarks>
/// <para>
/// A unit's free stretch around the period runs from the later of its previous booking's end and
/// now (but no later than the period's start) to its next booking's start, or without end.
/// Taking a unit for the period leaves it two stretches: from the stretch's start to the period's
/// start, and from the period's <c>BlockedUntil</c> to the stretch's end, or without end. The
/// other units keep theirs. Stretches elsewhere in the units' timelines are the same whichever
/// unit is taken, so they cannot change which choice leaves more, and are left out.
/// </para>
/// <para>
/// "Longest" compares stretches this way: one without end is longer than any with an end; of
/// two without end, the one that starts earlier is longer (it contains the other); of two with
/// an end, the one with more time is longer. Under this order the property holds for the
/// ranking as specified. It is stated for allocation without preferred units: those are taken
/// first whatever their fit, so with them the property does not hold, and is not meant to.
/// </para>
/// </remarks>
public sealed class BestFitPropertyTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);

    private static DateTimeOffset At(int halfHours) => Now.AddMinutes(30 * halfHours);

    private sealed record Booking(DateTimeOffset StartAt, DateTimeOffset BlockedUntil)
    {
        public override string ToString() => $"[{StartAt:dd HH:mm}, {BlockedUntil:dd HH:mm})";
    }

    private sealed record Unit(int AssetId, string AssetTag, bool Preferred, IReadOnlyList<Booking> Bookings)
    {
        public override string ToString() => $"{AssetTag}{(Preferred ? "*" : "")} {string.Join(" ", Bookings)}";
    }

    /// <summary>A stretch's size for comparing, as the remarks define "longest".</summary>
    private static (int WithoutEnd, long Size) SizeOf(DateTimeOffset start, DateTimeOffset? end) =>
        end is { } e ? (0, (e - start).Ticks) : (1, -start.UtcTicks);

    private sealed record World(DateTimeOffset StartAt, DateTimeOffset BlockedUntil, IReadOnlyList<Unit> Units)
    {
        public IReadOnlyList<Unit> FreeUnits =>
            [.. Units.Where(u => !u.Bookings.Any(b => BookingOverlap.Conflicts(StartAt, BlockedUntil, b.StartAt, b.BlockedUntil)))];

        /// <summary>The free units as allocation passes them to <see cref="BestFit.Rank"/>.</summary>
        public IReadOnlyList<BestFitCandidate> FreeCandidates =>
        [
            .. FreeUnits.Select(u => new BestFitCandidate(
                u.AssetId,
                u.AssetTag,
                u.Bookings.Where(b => b.BlockedUntil <= StartAt).Select(b => (DateTimeOffset?)b.BlockedUntil).Max(),
                u.Bookings.Where(b => b.StartAt >= BlockedUntil).Select(b => (DateTimeOffset?)b.StartAt).Min())
            {
                Preferred = u.Preferred,
            }),
        ];

        public IReadOnlyList<BestFitCandidate> Ranked => BestFit.Rank(StartAt, BlockedUntil, Now, FreeCandidates);

        /// <summary>A free unit's stretch around the period, from its bookings and now; worked out here, not by <see cref="BestFit"/>.</summary>
        private (DateTimeOffset Start, DateTimeOffset? End) StretchOf(Unit unit)
        {
            var start = unit.Bookings.Where(b => b.BlockedUntil <= StartAt).Select(b => b.BlockedUntil).Append(Now).Max();
            var end = unit.Bookings.Where(b => b.StartAt >= BlockedUntil).Select(b => (DateTimeOffset?)b.StartAt).Min();
            return (start < StartAt ? start : StartAt, end);
        }

        /// <summary>The longest free stretch among the free units once <paramref name="assetId"/> is taken for the period.</summary>
        public (int WithoutEnd, long Size) LongestLeftAfter(int assetId) => FreeUnits
            .SelectMany(u =>
            {
                var (start, end) = StretchOf(u);
                (int, long)[] left = u.AssetId == assetId
                    ? [SizeOf(start, StartAt), SizeOf(BlockedUntil, end)]
                    : [SizeOf(start, end)];
                return left;
            })
            .Max();

        public override string ToString() =>
            $"period [{StartAt:dd HH:mm}, {BlockedUntil:dd HH:mm}), now {Now:dd HH:mm}; {string.Join("; ", Units)}";
    }

    private static readonly Gen<Booking> Bookings =
        from start in Gen.Choose(-96, 192)
        from length in Gen.Choose(1, 48)
        select new Booking(At(start), At(start + length));

    private static readonly Gen<(bool Preferred, Booking[] Bookings)> UnitParts =
        from preferred in Gen.Choose(0, 3).Select(n => n == 0)
        from count in Gen.Choose(0, 3)
        from bookings in Gen.ArrayOf(Bookings, count)
        select (preferred, bookings);

    /// <summary>A period that starts from half an hour before now (an order confirmed late on its pickup day) to two days after.</summary>
    private static Gen<World> Worlds(bool withPreferences) =>
        from start in Gen.Choose(-1, 96)
        from length in Gen.Choose(1, 48)
        from count in Gen.Choose(1, 6)
        from tags in Gen.Shuffle(Enumerable.Range(1, count))
        from parts in Gen.ArrayOf(UnitParts, count)
        select new World(
            At(start),
            At(start + length),
            [.. parts.Select((p, i) => new Unit(i + 1, $"EXC-{tags[i]:D4}", withPreferences && p.Preferred, p.Bookings))]);

    [Fact]
    public void Only_free_units_are_ranked_each_exactly_once_preferred_first()
    {
        Check.One(Runs, Prop.ForAll(Worlds(withPreferences: true).ToArbitrary(), world =>
        {
            var ranked = world.Ranked;
            var eachFreeUnitOnce = ranked.Select(c => c.AssetId).Order().SequenceEqual(world.FreeUnits.Select(u => u.AssetId));
            var preferredFirst = ranked.SkipWhile(c => c.Preferred).All(c => !c.Preferred);

            // A busy unit given with the booking that conflicts as either neighbour is refused, never ranked.
            var busyRefused = world.Units.Except(world.FreeUnits).All(busy =>
            {
                var conflict = busy.Bookings.First(b => BookingOverlap.Conflicts(world.StartAt, world.BlockedUntil, b.StartAt, b.BlockedUntil));
                return Refused(world, new BestFitCandidate(busy.AssetId, busy.AssetTag, conflict.BlockedUntil, null))
                    && Refused(world, new BestFitCandidate(busy.AssetId, busy.AssetTag, null, conflict.StartAt));
            });

            return eachFreeUnitOnce && preferredFirst && busyRefused;
        }));
    }

    [Fact]
    public void Taking_the_first_ranked_unit_leaves_a_longest_free_stretch_at_least_as_long_as_any_other_choice()
    {
        Check.One(Runs, Prop.ForAll(Worlds(withPreferences: false).ToArbitrary(), world =>
        {
            if (world.FreeUnits.Count == 0)
            {
                return true;
            }

            var best = world.LongestLeftAfter(world.Ranked[0].AssetId);
            return world.FreeUnits.All(other => best.CompareTo(world.LongestLeftAfter(other.AssetId)) >= 0);
        }));
    }

    [Fact]
    public void The_ranking_does_not_depend_on_the_order_of_the_candidates()
    {
        var cases =
            from world in Worlds(withPreferences: true)
            from shuffled in Gen.Shuffle(world.FreeCandidates.ToArray())
            select (world, shuffled);

        Check.One(Runs, Prop.ForAll(cases.ToArbitrary(), c =>
            BestFit.Rank(c.world.StartAt, c.world.BlockedUntil, Now, c.shuffled).SequenceEqual(c.world.Ranked)));
    }

    private static bool Refused(World world, BestFitCandidate busy)
    {
        try
        {
            BestFit.Rank(world.StartAt, world.BlockedUntil, Now, [.. world.FreeCandidates, busy]);
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}

using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Availability;

namespace RentalMimic.UnitTests.Availability;

/// <summary>The design's M18 count of free units for a period from bookings already read: M3's conflict rule.</summary>
public sealed class ShiftedAvailabilityTests
{
    private static readonly DateTimeOffset Origin = new(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hours) => Origin.AddHours(hours);

    private static Gen<UnitBooking> Booking(int units) =>
        Gen.Choose(0, units - 1).SelectMany(asset => Gen.Choose(0, 200).SelectMany(start => Gen.Choose(1, 60).Select(length =>
            new UnitBooking(asset, At(start), At(start + length)))));

    [Fact]
    public void A_unit_with_no_conflicting_booking_is_free_and_one_with_a_clash_is_not()
    {
        var bookings = new[] { new UnitBooking(1, At(10), At(20)) };

        Assert.Equal(2, ShiftedAvailability.Free([1, 2], bookings, At(20), At(30), 0));
        Assert.Equal(1, ShiftedAvailability.Free([1, 2], bookings, At(19), At(30), 0));
        Assert.Equal(1, ShiftedAvailability.Free([1, 2], bookings, At(0), At(11), 0));
    }

    [Fact]
    public void The_turnaround_keeps_a_unit_busy_after_the_period_ends()
    {
        var bookings = new[] { new UnitBooking(1, At(30), At(40)) };

        Assert.Equal(1, ShiftedAvailability.Free([1], bookings, At(10), At(30), 0));
        Assert.Equal(0, ShiftedAvailability.Free([1], bookings, At(10), At(30), 60));
    }

    [Fact]
    public void The_count_is_the_units_without_a_conflict_by_the_definition_of_a_conflict_and_never_more_than_the_units()
    {
        var gen = Booking(4).ListOf().SelectMany(bookings => Gen.Choose(0, 200).SelectMany(start => Gen.Choose(1, 50)
            .SelectMany(length => Gen.Choose(0, 120).Select(turnaround => (bookings: bookings.ToList(), start, length, turnaround)))));

        Prop.ForAll(gen.ToArbitrary(), c =>
        {
            int[] units = [0, 1, 2, 3];
            var start = At(c.start);
            var end = At(c.start + c.length);
            var blocked = BookingOverlap.BlockedUntil(end, c.turnaround);
            var expected = units.Count(u => !c.bookings.Any(b => b.AssetId == u && BookingOverlap.Conflicts(start, blocked, b.StartAt, b.BlockedUntil)));
            var free = ShiftedAvailability.Free(units, c.bookings, start, end, c.turnaround);
            return free == expected && free <= units.Length;
        }).Check(Config.QuickThrowOnFailure.WithMaxTest(500));
    }

    [Fact]
    public void More_bookings_never_free_a_unit()
    {
        var gen = Booking(3).ListOf().SelectMany(bookings => Booking(3).Select(extra => (bookings: bookings.ToList(), extra)));

        Prop.ForAll(gen.ToArbitrary(), c =>
        {
            int[] units = [0, 1, 2];
            var without = ShiftedAvailability.Free(units, c.bookings, At(50), At(80), 30);
            var with = ShiftedAvailability.Free(units, [.. c.bookings, c.extra], At(50), At(80), 30);
            return with <= without;
        }).Check(Config.QuickThrowOnFailure.WithMaxTest(300));
    }
}

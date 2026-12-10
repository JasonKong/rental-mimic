using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Availability;

namespace RentalMimic.UnitTests.Availability;

/// <summary>The design's M19 service schedule: due an interval after the last service, or after the day the unit was acquired.</summary>
public sealed class ServiceDueCalculatorTests
{
    private static readonly DateOnly Origin = new(2026, 1, 1);

    private static Gen<DateOnly> Day => Gen.Choose(0, 1000).Select(n => Origin.AddDays(n));

    private static Gen<List<DateOnly>> Days => Gen.ListOf(Day).Select(list => list.ToList());

    private static void Check(Func<DateOnly, int, List<DateOnly>, bool> property) =>
        Prop.ForAll(
            Day.SelectMany(acquired => Gen.Choose(1, 730).SelectMany(interval => Days.Select(ends => (acquired, interval, ends)))).ToArbitrary(),
            c => property(c.acquired, c.interval, c.ends)).Check(Config.QuickThrowOnFailure.WithMaxTest(1000));

    [Fact]
    public void A_unit_with_no_interval_is_never_due()
    {
        Check((acquired, _, ends) => ServiceDueCalculator.Of(acquired, null, ends).DueOn is null);
    }

    [Fact]
    public void The_unit_is_due_an_interval_after_its_last_service_or_its_acquisition()
    {
        Check((acquired, interval, ends) =>
        {
            var status = ServiceDueCalculator.Of(acquired, interval, ends);
            var last = ends.Count == 0 ? acquired : new[] { acquired }.Concat(ends).Max();
            return status.LastService == last && status.DueOn == last.AddDays(interval);
        });
    }

    [Fact]
    public void A_service_never_makes_a_unit_due_sooner()
    {
        Check((acquired, interval, ends) =>
        {
            var before = ServiceDueCalculator.Of(acquired, interval, ends);
            var after = ServiceDueCalculator.Of(acquired, interval, [.. ends, Origin.AddDays(ends.Count * 7)]);
            return after.DueOn >= before.DueOn;
        });
    }

    [Fact]
    public void A_longer_interval_never_makes_a_unit_due_sooner()
    {
        Check((acquired, interval, ends) =>
            ServiceDueCalculator.Of(acquired, interval + 1, ends).DueOn > ServiceDueCalculator.Of(acquired, interval, ends).DueOn);
    }

    [Fact]
    public void The_order_services_are_given_in_does_not_matter()
    {
        Check((acquired, interval, ends) =>
            ServiceDueCalculator.Of(acquired, interval, ends) == ServiceDueCalculator.Of(acquired, interval, Enumerable.Reverse(ends)));
    }

    [Fact]
    public void Days_overdue_is_negative_before_the_due_date_zero_on_it_and_positive_after()
    {
        var status = ServiceDueCalculator.Of(new DateOnly(2027, 1, 1), 30, []);

        Assert.Equal(new DateOnly(2027, 1, 31), status.DueOn);
        Assert.Equal(-1, status.DaysOverdue(new DateOnly(2027, 1, 30)));
        Assert.Equal(0, status.DaysOverdue(new DateOnly(2027, 1, 31)));
        Assert.Equal(5, status.DaysOverdue(new DateOnly(2027, 2, 5)));
        Assert.Null(ServiceDueCalculator.Of(new DateOnly(2027, 1, 1), null, []).DaysOverdue(new DateOnly(2027, 2, 5)));
    }
}

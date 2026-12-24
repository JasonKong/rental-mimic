using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.UnitTests.Orders;

/// <summary>The design's M19 reminders: what an order is due, from its status, its times and what was already sent.</summary>
public sealed class ReminderPlannerTests
{
    private static readonly DateTimeOffset Start = new(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly OrderStatus[] Statuses = Enum.GetValues<OrderStatus>();

    private static Gen<ReminderCandidate> Candidate =>
        Gen.Elements(Statuses).SelectMany(status =>
            Gen.Choose(-72 * 60, 72 * 60).SelectMany(pickupMinutes =>
                Gen.Choose(60, 7 * 24 * 60).SelectMany(length =>
                    Gen.SubListOf(Enum.GetValues<ReminderKind>()).Select(sent =>
                        new ReminderCandidate(
                            1, status, Start.AddMinutes(pickupMinutes), Start.AddMinutes(pickupMinutes + length), sent.ToHashSet())))));

    private static Gen<(ReminderCandidate Order, DateTimeOffset Now)> Case =>
        Candidate.SelectMany(order => Gen.Choose(-96 * 60, 240 * 60).Select(minutes => (order, Start.AddMinutes(minutes))));

    private static void Check(Func<ReminderCandidate, DateTimeOffset, bool> property) =>
        Prop.ForAll(Case.ToArbitrary(), c => property(c.Order, c.Now)).Check(Config.QuickThrowOnFailure.WithMaxTest(1000));

    [Fact]
    public void A_reminder_that_was_sent_is_never_planned_again_and_none_is_planned_twice()
    {
        Check((order, now) =>
        {
            var due = ReminderPlanner.Due(order, now);
            return due.All(kind => !order.Sent.Contains(kind)) && due.Distinct().Count() == due.Count;
        });
    }

    [Fact]
    public void Only_a_quote_a_reserved_or_an_on_rent_order_is_ever_reminded_and_each_gets_its_own_kinds()
    {
        Check((order, now) =>
        {
            var due = ReminderPlanner.Due(order, now);
            return order.Status switch
            {
                OrderStatus.Quote => due.All(k => k == ReminderKind.QuoteLapsing),
                OrderStatus.Reserved => due.All(k => k == ReminderKind.PickupTomorrow),
                OrderStatus.OnRent => due.All(k => k is ReminderKind.ReturnTomorrow or ReminderKind.ReturnOverdue),
                _ => due.Count == 0,
            };
        });
    }

    [Fact]
    public void A_pickup_reminder_comes_only_in_the_24_hours_before_the_pickup()
    {
        Check((order, now) =>
        {
            var planned = ReminderPlanner.Due(order, now).Contains(ReminderKind.PickupTomorrow);
            var expected = order.Status == OrderStatus.Reserved
                && !order.Sent.Contains(ReminderKind.PickupTomorrow)
                && now >= order.PickupAt - TimeSpan.FromHours(24)
                && now < order.PickupAt;
            return planned == expected;
        });
    }

    [Fact]
    public void A_return_reminder_comes_in_the_24_hours_before_the_return_and_an_overdue_one_from_two_hours_after_it()
    {
        Check((order, now) =>
        {
            var due = ReminderPlanner.Due(order, now);
            var onRent = order.Status == OrderStatus.OnRent;
            var tomorrow = onRent && !order.Sent.Contains(ReminderKind.ReturnTomorrow)
                && now >= order.ReturnAt - TimeSpan.FromHours(24) && now < order.ReturnAt;
            var overdue = onRent && !order.Sent.Contains(ReminderKind.ReturnOverdue)
                && now >= order.ReturnAt + TimeSpan.FromHours(2);
            return due.Contains(ReminderKind.ReturnTomorrow) == tomorrow && due.Contains(ReminderKind.ReturnOverdue) == overdue;
        });
    }

    [Fact]
    public void Once_everything_due_is_sent_nothing_is_due_at_the_same_time()
    {
        Check((order, now) =>
        {
            var after = order with { Sent = order.Sent.Concat(ReminderPlanner.Due(order, now)).ToHashSet() };
            return ReminderPlanner.Due(after, now).Count == 0;
        });
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(-1, false)]
    public void A_quote_is_lapsing_on_its_last_day_and_the_day_before(int daysLeft, bool due)
    {
        var today = new DateOnly(2027, 3, 1);
        var now = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var quote = new ReminderCandidate(1, OrderStatus.Quote, now.AddDays(10), now.AddDays(12), new HashSet<ReminderKind>(), today.AddDays(daysLeft), today);

        Assert.Equal(due ? [ReminderKind.QuoteLapsing] : [], ReminderPlanner.Due(quote, now));
    }
}

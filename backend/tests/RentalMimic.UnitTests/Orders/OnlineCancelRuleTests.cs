using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.UnitTests.Orders;

/// <summary>The design's M13 rule: a reserved online order can be cancelled online until 24 hours before its pickup.</summary>
public sealed class OnlineCancelRuleTests
{
    private static readonly DateTimeOffset Pickup = new(2027, 3, 4, 8, 0, 0, TimeSpan.FromHours(13));

    [Fact]
    public void A_reserved_online_order_can_be_cancelled_until_24_hours_before_its_pickup()
    {
        var until = Pickup.AddHours(-24);

        var early = OnlineCancelRule.Decide(OrderStatus.Reserved, OrderSource.Online, Pickup, until.AddTicks(-1));
        var atTheLimit = OnlineCancelRule.Decide(OrderStatus.Reserved, OrderSource.Online, Pickup, until);

        Assert.Equal(new OnlineCancel(true, until, null), early);
        Assert.Equal((false, until), (atTheLimit.Allowed, atTheLimit.Until));
        Assert.Contains(OnlineCancelRule.CallTheBranch, atTheLimit.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_order_staff_made_is_never_cancelled_online()
    {
        var decision = OnlineCancelRule.Decide(OrderStatus.Reserved, OrderSource.BackOffice, Pickup, Pickup.AddDays(-30));

        Assert.Equal((false, null), (decision.Allowed, decision.Until));
        Assert.Contains(OnlineCancelRule.CallTheBranch, decision.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OrderStatus.Quote)]
    [InlineData(OrderStatus.OnRent)]
    [InlineData(OrderStatus.Returned)]
    [InlineData(OrderStatus.Closed)]
    [InlineData(OrderStatus.Cancelled)]
    public void Only_a_reserved_order_can_be_cancelled(OrderStatus status) =>
        Assert.Equal(
            new OnlineCancel(false, null, "Only a reserved order can be cancelled."),
            OnlineCancelRule.Decide(status, OrderSource.Online, Pickup, Pickup.AddDays(-30)));

    [Fact]
    public void Across_the_end_of_daylight_saving_the_24_hours_are_elapsed_time()
    {
        // NZDT (+13) ends at 3 am on Sunday 4 April 2027, when the clocks go back to 2 am NZST (+12).
        var pickup = BranchTime.ToInstant(new DateTime(2027, 4, 4, 10, 0, 0), "Pacific/Auckland")!.Value;

        var decision = OnlineCancelRule.Decide(OrderStatus.Reserved, OrderSource.Online, pickup, pickup.AddDays(-2));

        var until = BranchTime.AtBranch(decision.Until!.Value, "Pacific/Auckland");
        Assert.Equal(new DateTime(2027, 4, 3, 11, 0, 0), until.DateTime);
        Assert.Equal(TimeSpan.FromHours(13), until.Offset);
    }
}

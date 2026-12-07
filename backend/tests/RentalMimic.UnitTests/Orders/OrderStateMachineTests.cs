using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.UnitTests.Orders;

/// <summary>The state machine of the design's M5 section.</summary>
public sealed class OrderStateMachineTests
{
    private static readonly DateOnly Today = new(2027, 3, 10);

    /// <summary>A quote valid for days to come, with its pickup today: no date rule refuses.</summary>
    private static readonly OrderDates Open = new(Today, Today.AddDays(5), Today);

    /// <summary>
    /// Every status against every action, when no date rule refuses: the status it leads to, or
    /// null when it is refused.
    /// </summary>
    public static TheoryData<OrderStatus, OrderAction, OrderStatus?> Pairs()
    {
        var allowed = new Dictionary<(OrderStatus, OrderAction), OrderStatus>
        {
            [(OrderStatus.Quote, OrderAction.Edit)] = OrderStatus.Quote,
            [(OrderStatus.Quote, OrderAction.Confirm)] = OrderStatus.Reserved,
            [(OrderStatus.Quote, OrderAction.Cancel)] = OrderStatus.Cancelled,
            [(OrderStatus.Reserved, OrderAction.Edit)] = OrderStatus.Reserved,
            [(OrderStatus.Reserved, OrderAction.CheckOut)] = OrderStatus.OnRent,
            [(OrderStatus.Reserved, OrderAction.Cancel)] = OrderStatus.Cancelled,
            [(OrderStatus.OnRent, OrderAction.CheckIn)] = OrderStatus.Returned,
            [(OrderStatus.Returned, OrderAction.Close)] = OrderStatus.Closed,
        };

        var data = new TheoryData<OrderStatus, OrderAction, OrderStatus?>();
        foreach (var status in Enum.GetValues<OrderStatus>())
        {
            foreach (var action in Enum.GetValues<OrderAction>())
            {
                data.Add(status, action, allowed.TryGetValue((status, action), out var to) ? to : null);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Every_status_and_action_is_allowed_or_refused(OrderStatus status, OrderAction action, OrderStatus? to)
    {
        var transition = OrderStateMachine.Decide(status, action, Open);

        if (to is { } expected)
        {
            Assert.Equal(new OrderTransition.Allowed(expected), transition);
        }
        else
        {
            var refused = Assert.IsType<OrderTransition.Refused>(transition);
            Assert.False(string.IsNullOrWhiteSpace(refused.Reason));
        }
    }

    [Theory]
    [InlineData(true, OrderStatus.OnRent)]
    [InlineData(false, OrderStatus.Returned)]
    public void Check_in_keeps_an_order_on_rent_while_units_are_still_out(bool unitsStillOut, OrderStatus to) =>
        Assert.Equal(new OrderTransition.Allowed(to), OrderStateMachine.Decide(OrderStatus.OnRent, OrderAction.CheckIn, Open, unitsStillOut));

    [Fact]
    public void A_refusal_names_the_status_and_the_action()
    {
        var refused = Assert.IsType<OrderTransition.Refused>(OrderStateMachine.Decide(OrderStatus.Closed, OrderAction.CheckIn, Open));

        Assert.Equal("A closed order cannot be checked in.", refused.Reason);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-14, true)]
    [InlineData(-1, true)]
    [InlineData(1, false)]
    public void Confirm_needs_the_quote_to_be_valid_on_the_branch_date(int daysAfterLastValidDay, bool allowed)
    {
        var lastValidDay = Today.AddDays(-daysAfterLastValidDay);
        var dates = new OrderDates(Today, lastValidDay, Today.AddDays(3));

        var transition = OrderStateMachine.Decide(OrderStatus.Quote, OrderAction.Confirm, dates);

        if (allowed)
        {
            Assert.Equal(new OrderTransition.Allowed(OrderStatus.Reserved), transition);
        }
        else
        {
            var refused = Assert.IsType<OrderTransition.Refused>(transition);
            Assert.Equal("The quote expired after 9 Mar 2027. Edit it to price it again.", refused.Reason);
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, true)]
    [InlineData(-1, false)]
    public void Confirm_needs_the_pickup_date_at_the_branch_not_to_have_passed(int daysUntilPickup, bool allowed)
    {
        var dates = new OrderDates(Today, Today.AddDays(5), Today.AddDays(daysUntilPickup));

        var transition = OrderStateMachine.Decide(OrderStatus.Quote, OrderAction.Confirm, dates);

        if (allowed)
        {
            Assert.Equal(new OrderTransition.Allowed(OrderStatus.Reserved), transition);
        }
        else
        {
            var refused = Assert.IsType<OrderTransition.Refused>(transition);
            Assert.Equal("The pickup date, 9 Mar 2027, has passed. Edit the dates first.", refused.Reason);
        }
    }

    [Fact]
    public void An_expired_quote_can_still_be_edited_and_cancelled()
    {
        var dates = new OrderDates(Today, Today.AddDays(-1), Today.AddDays(3));

        Assert.Equal([OrderAction.Edit, OrderAction.Cancel], OrderStateMachine.AllowedActions(OrderStatus.Quote, dates));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(-3, true)]
    public void Check_out_is_allowed_from_the_pickup_date_at_the_branch(int daysUntilPickup, bool allowed)
    {
        var dates = new OrderDates(Today, Today, Today.AddDays(daysUntilPickup));

        var transition = OrderStateMachine.Decide(OrderStatus.Reserved, OrderAction.CheckOut, dates);

        if (allowed)
        {
            Assert.Equal(new OrderTransition.Allowed(OrderStatus.OnRent), transition);
        }
        else
        {
            var refused = Assert.IsType<OrderTransition.Refused>(transition);
            Assert.Equal("The order can be checked out from 11 Mar 2027.", refused.Reason);
        }
    }

    public static TheoryData<OrderStatus, OrderAction[]> Allowed() => new()
    {
        { OrderStatus.Quote, [OrderAction.Edit, OrderAction.Confirm, OrderAction.Cancel] },
        { OrderStatus.Reserved, [OrderAction.Edit, OrderAction.CheckOut, OrderAction.Cancel] },
        { OrderStatus.OnRent, [OrderAction.CheckIn] },
        { OrderStatus.Returned, [OrderAction.Close] },
        { OrderStatus.Closed, [] },
        { OrderStatus.Cancelled, [] },
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public void Allowed_actions_are_those_the_machine_allows(OrderStatus status, OrderAction[] actions)
    {
        Assert.Equal(actions, OrderStateMachine.AllowedActions(status, Open));
    }

    [Fact]
    public void A_reserved_order_before_its_pickup_date_cannot_be_checked_out_yet()
    {
        var dates = new OrderDates(Today, Today, Today.AddDays(2));

        Assert.Equal([OrderAction.Edit, OrderAction.Cancel], OrderStateMachine.AllowedActions(OrderStatus.Reserved, dates));
    }

    [Fact]
    public void A_quote_is_valid_for_14_days_after_the_branch_date()
    {
        Assert.Equal(new DateOnly(2027, 3, 24), OrderStateMachine.QuoteValidUntil(Today));
    }
}

using RentalMimic.Api.Modules.Transfers;

namespace RentalMimic.UnitTests.Transfers;

/// <summary>The transfer state machine of the design's M8 section.</summary>
public sealed class TransferStateMachineTests
{
    private static readonly DateOnly Today = new(2027, 3, 10);

    /// <summary>
    /// Every status against every action, on the dispatch date: the status it leads to, or null
    /// when it is refused.
    /// </summary>
    public static TheoryData<TransferStatus, TransferAction, TransferStatus?> Pairs()
    {
        var allowed = new Dictionary<(TransferStatus, TransferAction), TransferStatus>
        {
            [(TransferStatus.Requested, TransferAction.Dispatch)] = TransferStatus.InTransit,
            [(TransferStatus.Requested, TransferAction.Cancel)] = TransferStatus.Cancelled,
            [(TransferStatus.InTransit, TransferAction.Receive)] = TransferStatus.Received,
        };

        var data = new TheoryData<TransferStatus, TransferAction, TransferStatus?>();
        foreach (var status in Enum.GetValues<TransferStatus>())
        {
            foreach (var action in Enum.GetValues<TransferAction>())
            {
                data.Add(status, action, allowed.TryGetValue((status, action), out var to) ? to : null);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Every_status_and_action_is_allowed_or_refused(TransferStatus status, TransferAction action, TransferStatus? to)
    {
        var transition = TransferStateMachine.Decide(status, action, Today, Today);

        if (to is { } expected)
        {
            Assert.Equal(new TransferTransition.Allowed(expected), transition);
        }
        else
        {
            var refused = Assert.IsType<TransferTransition.Refused>(transition);
            Assert.StartsWith(TransferStateMachine.Describe(status), refused.Reason, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void A_transfer_is_dispatched_from_its_dispatch_date_at_the_source(int daysAfter, bool allowed)
    {
        var transition = TransferStateMachine.Decide(TransferStatus.Requested, TransferAction.Dispatch, Today.AddDays(daysAfter), Today);

        if (allowed)
        {
            Assert.Equal(new TransferTransition.Allowed(TransferStatus.InTransit), transition);
        }
        else
        {
            Assert.Equal(new TransferTransition.Refused("The transfer can be dispatched from 10 Mar 2027."), transition);
        }
    }

    [Fact]
    public void Cancelling_does_not_wait_for_the_dispatch_date()
    {
        Assert.Equal(
            new TransferTransition.Allowed(TransferStatus.Cancelled),
            TransferStateMachine.Decide(TransferStatus.Requested, TransferAction.Cancel, Today.AddDays(-5), Today));
    }

    [Theory]
    [InlineData(TransferStatus.Requested, -1, new[] { TransferAction.Cancel })]
    [InlineData(TransferStatus.Requested, 0, new[] { TransferAction.Dispatch, TransferAction.Cancel })]
    [InlineData(TransferStatus.InTransit, 0, new[] { TransferAction.Receive })]
    [InlineData(TransferStatus.Received, 0, new TransferAction[0])]
    [InlineData(TransferStatus.Cancelled, 0, new TransferAction[0])]
    public void The_allowed_actions_are_those_it_would_allow_now(TransferStatus status, int daysAfter, TransferAction[] expected)
    {
        Assert.Equal(expected, TransferStateMachine.AllowedActions(status, Today.AddDays(daysAfter), Today));
    }
}

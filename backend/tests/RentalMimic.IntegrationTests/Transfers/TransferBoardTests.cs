using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Transfers;

/// <summary>The branch board's transfer lists: those to dispatch on the date or before, and those on their way to the branch.</summary>
public sealed class TransferBoardTests(ApiFactory api) : TransferTestBase(api)
{
    private Task<BranchBoard> BoardAsync(HttpClient client, int branchId, string? date = null) =>
        GetAsync<BranchBoard>(client, $"/api/branches/{branchId}/board{(date is null ? "" : $"?date={date}")}");

    [Fact]
    public async Task The_source_lists_requested_transfers_due_on_the_date_or_before()
    {
        TransferResponse tuesday;
        TransferResponse wednesday;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            tuesday = await RequestedAsync(manager, NewTransfer());
            wednesday = await RequestedAsync(manager, NewTransfer(
                dispatchAt: "2027-03-03T09:00", arriveAt: "2027-03-04T12:00", assetIds: [AucklandMinis[1].Id]));
            var cancelled = await RequestedAsync(manager, NewTransfer(
                dispatchAt: "2027-03-02T10:00", arriveAt: "2027-03-04T12:00", assetIds: [AucklandLoader.Id]));
            await ActedAsync(manager, cancelled, "cancel", new { });
        }

        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var onTuesday = await BoardAsync(staff, World.Auckland.Id, "2027-03-02");
        var onWednesday = await BoardAsync(staff, World.Auckland.Id, "2027-03-03");
        var onMonday = await BoardAsync(staff, World.Auckland.Id, "2027-03-01");

        var due = Assert.Single(onTuesday.TransfersToDispatch);
        Assert.Equal(
            (tuesday.Id, tuesday.Number, TransferStatus.Requested, "AKL01", "HAM01", Nz(Tuesday9), Nz(Wednesday12)),
            (due.Id, due.Number, due.Status, due.FromCode, due.ToCode, due.DispatchAt, due.ArriveAt));
        Assert.Equal(["EXC-0001"], due.Units);
        Assert.Equal(TimeSpan.FromHours(13), due.DispatchAt.Offset);
        Assert.Equal([tuesday.Id, wednesday.Id], onWednesday.TransfersToDispatch.Select(t => t.Id));
        Assert.Empty(onMonday.TransfersToDispatch);
        Assert.Empty(onTuesday.TransfersInTransit);
    }

    [Fact]
    public async Task The_destination_lists_transfers_on_their_way_until_they_are_received()
    {
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            transfer = await RequestedAsync(manager, NewTransfer(assetIds: [.. AucklandMinis.Select(a => a.Id)]));
        }

        using (var staff = await LaterAsync(TimeSpan.FromHours(11)))
        {
            transfer = await ActedAsync(staff, transfer, "dispatch");
            Assert.Empty((await BoardAsync(staff, World.Auckland.Id)).TransfersToDispatch);
        }

        using var hamilton = await LaterAsync(TimeSpan.FromHours(2), HamiltonStaffEmail);
        var board = await BoardAsync(hamilton, World.Hamilton.Id, "2027-03-10");

        var coming = Assert.Single(board.TransfersInTransit);
        Assert.Equal((transfer.Id, TransferStatus.InTransit, "AKL01", "Auckland"), (coming.Id, coming.Status, coming.FromCode, coming.FromName));
        Assert.Equal(["EXC-0001", "EXC-0002"], coming.Units);
        Assert.Empty(board.TransfersToDispatch);

        await ActedAsync(hamilton, transfer, "receive");

        Assert.Empty((await BoardAsync(hamilton, World.Hamilton.Id)).TransfersInTransit);
    }
}

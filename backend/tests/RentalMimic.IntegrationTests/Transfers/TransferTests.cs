using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Transfers;

/// <summary>The transfer rules of the design's M8 section: requests, the units in transit, and each action.</summary>
public sealed class TransferTests(ApiFactory api) : TransferTestBase(api)
{
    [Fact]
    public async Task A_request_books_each_unit_from_the_dispatch_without_end()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);

        var transfer = await RequestedAsync(manager, NewTransfer(note: "  For the Hamilton job  "));

        Assert.Matches(@"^TRF-\d{5,}$", transfer.Number);
        Assert.Equal(TransferStatus.Requested, transfer.Status);
        Assert.Equal(("AKL01", "HAM01"), (transfer.From.Code, transfer.To.Code));
        Assert.Equal((Nz(Tuesday9), Nz(Wednesday12)), (transfer.DispatchAt, transfer.ArriveAt));
        Assert.Equal(TimeSpan.FromHours(13), transfer.DispatchAt.Offset);
        Assert.Equal("For the Hamilton job", transfer.Note);
        var unit = Assert.Single(transfer.Units);
        Assert.Equal(("EXC-0001", "EXC-17", AssetStatus.InService), (unit.AssetTag, unit.Sku, unit.Status));
        Assert.Equal([TransferAction.Cancel], transfer.AllowedActions);
        var booking = Assert.Single(await TransferBookingsAsync());
        Assert.Equal(
            (AucklandMinis[0].Id, BookingStatus.Active, Nz(Tuesday9), Nz(Wednesday12), TransferBookings.OpenEnd),
            (booking.AssetId, booking.Status, booking.StartAt, booking.EndAt, booking.BlockedUntil));
        Assert.Equal($"{transfer.Number} to HAM01", booking.Note);
    }

    [Fact]
    public async Task A_unit_in_transit_is_free_at_neither_branch_and_free_at_the_destination_once_received()
    {
        var thursday = $"&from=2027-03-04T08:00&to=2027-03-04T17:00";
        var aucklandMinis = $"/api/availability?branchId={World.Auckland.Id}&productId={Mini.Id}{thursday}";
        var hamiltonMinis = $"/api/availability?branchId={World.Hamilton.Id}&productId={Mini.Id}{thursday}";
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            transfer = await RequestedAsync(manager, NewTransfer());
        }

        using (var staff = await LaterAsync(TimeSpan.FromHours(11)))
        {
            transfer = await ActedAsync(staff, transfer, "dispatch");
        }

        using (var admin = await SignedInClientAsync(TestData.AdminEmail))
        {
            var atSource = await GetAsync<AvailabilityResponse>(admin, aucklandMinis);
            var atDestination = await GetAsync<AvailabilityResponse>(admin, hamiltonMinis);
            Assert.Equal((2, 1), (atSource.InService, atSource.Free));
            Assert.Equal([AucklandMinis[1].Id], atSource.FreeAssetIds);
            Assert.Equal((1, 1), (atDestination.InService, atDestination.Free));
            Assert.DoesNotContain(AucklandMinis[0].Id, atDestination.FreeAssetIds);
        }

        using (var hamilton = await LaterAsync(TimeSpan.FromHours(27), HamiltonStaffEmail))
        {
            transfer = await ActedAsync(hamilton, transfer, "receive");
        }

        Assert.Equal(TransferStatus.Received, transfer.Status);
        Assert.Equal((Nz(Wednesday12), "ham.staff"), (transfer.ReceivedAt, transfer.ReceivedBy?.Name));
        Assert.Equal(World.Hamilton.Id, await BranchOfAsync(AucklandMinis[0]));
        var booking = Assert.Single(await TransferBookingsAsync());
        Assert.Equal((Nz(Tuesday9), Nz(Wednesday12), Nz(Wednesday12)), (booking.StartAt, booking.EndAt, booking.BlockedUntil));
        using (var admin = await SignedInClientAsync(TestData.AdminEmail))
        {
            var atSource = await GetAsync<AvailabilityResponse>(admin, aucklandMinis);
            var atDestination = await GetAsync<AvailabilityResponse>(admin, hamiltonMinis);
            Assert.Equal((1, 1), (atSource.InService, atSource.Free));
            Assert.Equal((2, 2), (atDestination.InService, atDestination.Free));
            Assert.Contains(AucklandMinis[0].Id, atDestination.FreeAssetIds);
        }
    }

    [Fact]
    public async Task A_unit_booked_after_the_dispatch_is_refused_with_its_tag()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        var order = await ConfirmedAsync(manager, await CreateOrderAsync(manager, NewOrder(lines: [(Mini.Id, 2)])));

        var response = await PostTransferAsync(manager, NewTransfer(assetIds: [.. AucklandMinis.Select(a => a.Id)]));

        await AssertProblem(response, HttpStatusCode.Conflict, "CONFLICT");
        Assert.Contains("EXC-0001 and EXC-0002 are booked after the dispatch.", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(2, Tags(order).Length);
        Assert.Empty(await TransferBookingsAsync());
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<Transfer>().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_booking_that_ends_before_the_dispatch_does_not_stop_the_transfer()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        var block = await manager.SendJsonAsync(
            HttpMethod.Post,
            "/api/availability/maintenance",
            new { assetIds = new[] { AucklandMinis[0].Id }, startAt = "2027-03-02T07:00", endAt = Tuesday9, note = "Check the tracks" });
        Assert.Equal(HttpStatusCode.Created, block.StatusCode);

        var response = await PostTransferAsync(manager, NewTransfer());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public static TheoryData<string, string> Invalid() => new()
    {
        { "same branches", "toBranchId" },
        { "unknown branch", "fromBranchId" },
        { "dispatch in the past", "dispatchAt" },
        { "dispatch more than 365 days ahead", "dispatchAt" },
        { "dispatch before opening", "dispatchAt" },
        { "dispatch with an offset", "dispatchAt" },
        { "arrival before the dispatch", "arriveAt" },
        { "arrival more than 30 days later", "arriveAt" },
        { "arrival after closing", "arriveAt" },
        { "no units", "assetIds" },
        { "21 units", "assetIds" },
        { "a unit twice", "assetIds[1]" },
        { "an unknown unit", "assetIds[0]" },
        { "a unit at another branch", "assetIds[0]" },
        { "a retired unit", "assetIds[0]" },
        { "a note of 201 characters", "note" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Requests_that_break_a_rule_are_refused_with_the_field(string rule, string field)
    {
        var hamiltonMini = await Api.QueryAsync(db => db.Set<Asset>().Where(a => a.AssetTag == "EXC-0101").Select(a => a.Id).SingleAsync(Ct));
        if (rule == "a retired unit")
        {
            await SetStatusAsync(AucklandMinis[0], AssetStatus.Retired);
        }

        var first = AucklandMinis[0].Id;
        var body = rule switch
        {
            "same branches" => NewTransfer(toBranchId: World.Auckland.Id),
            "unknown branch" => NewTransfer(fromBranchId: 999_999),
            "dispatch in the past" => NewTransfer(dispatchAt: "2027-03-01T16:00"),
            "dispatch more than 365 days ahead" => NewTransfer(dispatchAt: "2028-03-02T09:00", arriveAt: "2028-03-03T12:00"),
            "dispatch before opening" => NewTransfer(dispatchAt: "2027-03-02T06:00"),
            "dispatch with an offset" => NewTransfer(dispatchAt: "2027-03-02T09:00+13:00"),
            "arrival before the dispatch" => NewTransfer(arriveAt: "2027-03-02T08:00"),
            "arrival more than 30 days later" => NewTransfer(arriveAt: "2027-04-05T12:00"),
            "arrival after closing" => NewTransfer(arriveAt: "2027-03-03T18:00"),
            "no units" => new { fromBranchId = World.Auckland.Id, toBranchId = World.Hamilton.Id, dispatchAt = Tuesday9, arriveAt = Wednesday12, assetIds = Array.Empty<int>() },
            "21 units" => NewTransfer(assetIds: [.. Enumerable.Range(1, 21)]),
            "a unit twice" => NewTransfer(assetIds: [first, first]),
            "an unknown unit" => NewTransfer(assetIds: [999_999]),
            "a unit at another branch" => NewTransfer(assetIds: [hamiltonMini]),
            "a retired unit" => NewTransfer(),
            "a note of 201 characters" => NewTransfer(note: new string('n', 201)),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, null),
        };
        using var manager = await ClientForAsync(Actor.OwnManager);

        var response = await PostTransferAsync(manager, body);

        await AssertFieldError(response, field);
        Assert.Empty(await TransferBookingsAsync());
    }

    [Fact]
    public async Task Dispatch_waits_for_the_dispatch_date_at_the_source()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        var transfer = await RequestedAsync(manager, NewTransfer());

        var response = await ActAsync(manager, transfer, "dispatch");

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains("The transfer can be dispatched from 2 Mar 2027.", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Dispatch_records_who_sent_it_and_offers_only_receipt_to_the_destination()
    {
        int id;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            id = (await RequestedAsync(manager, NewTransfer())).Id;
        }

        using var staff = await LaterAsync(TimeSpan.FromHours(11));
        var transfer = await GetTransferAsync(staff, id);
        Assert.Equal([TransferAction.Dispatch], transfer.AllowedActions);

        transfer = await ActedAsync(staff, transfer, "dispatch");

        Assert.Equal(TransferStatus.InTransit, transfer.Status);
        Assert.Equal((Nz(Tuesday9), "akl.staff"), (transfer.DispatchedAt, transfer.DispatchedBy?.Name));
        Assert.Empty(transfer.AllowedActions);
        using var hamilton = await SignedInClientAsync(HamiltonStaffEmail);
        Assert.Equal([TransferAction.Receive], (await GetTransferAsync(hamilton, transfer.Id)).AllowedActions);
        Assert.Equal(World.Auckland.Id, await BranchOfAsync(AucklandMinis[0]));
    }

    [Fact]
    public async Task An_early_dispatch_moves_the_booking_to_start_at_the_dispatch()
    {
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            transfer = await RequestedAsync(manager, NewTransfer(dispatchAt: "2027-03-02T15:00"));
        }

        using var staff = await LaterAsync(TimeSpan.FromHours(10));
        transfer = await ActedAsync(staff, transfer, "dispatch");

        Assert.Equal(Nz(Tuesday8), transfer.DispatchedAt);
        Assert.Equal(Nz("2027-03-02T15:00"), transfer.DispatchAt);
        var booking = Assert.Single(await TransferBookingsAsync());
        Assert.Equal((Nz(Tuesday8), TransferBookings.OpenEnd), (booking.StartAt, booking.BlockedUntil));
    }

    [Fact]
    public async Task An_early_dispatch_is_refused_while_another_booking_holds_the_unit()
    {
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            var block = await manager.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/maintenance",
                new { assetIds = new[] { AucklandMinis[0].Id }, startAt = "2027-03-02T07:00", endAt = "2027-03-02T12:00", note = "Service" });
            Assert.Equal(HttpStatusCode.Created, block.StatusCode);
            transfer = await RequestedAsync(manager, NewTransfer(dispatchAt: "2027-03-02T15:00"));
        }

        using var staff = await LaterAsync(TimeSpan.FromHours(10));
        var response = await ActAsync(staff, transfer, "dispatch");

        await AssertProblem(response, HttpStatusCode.Conflict, "CONFLICT");
        Assert.Contains("EXC-0001 is booked until Tue 2 Mar 12:00; send it then, or at the planned time.", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(Nz("2027-03-02T15:00"), Assert.Single(await TransferBookingsAsync()).StartAt);
    }

    [Fact]
    public async Task A_unit_on_hire_cannot_be_dispatched_until_it_is_checked_in()
    {
        TransferResponse transfer;
        OrderResponse order;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            order = await ConfirmedAsync(manager, await CreateOrderAsync(manager, NewOrder(returnAt: "2027-03-02T12:00")));
            var unit = order.Lines.Single().Assets.Single();
            transfer = await RequestedAsync(manager, NewTransfer(dispatchAt: "2027-03-02T15:00", assetIds: [unit.AssetId]));
        }

        using (var staff = await LaterAsync(TimeSpan.FromHours(10)))
        {
            order = await CheckedOutAsync(staff, order);
        }

        using (var staff = await LaterAsync(TimeSpan.FromHours(7)))
        {
            var response = await ActAsync(staff, transfer, "dispatch");

            await AssertProblem(response, HttpStatusCode.Conflict, "CONFLICT");
            Assert.Contains($"{Tags(order)[0]} is on hire on {order.Number}; check it in first.", await response.Content.ReadAsStringAsync(Ct));

            await CheckedInAsync(staff, order);
            Assert.Equal(TransferStatus.InTransit, (await ActedAsync(staff, transfer, "dispatch")).Status);
        }
    }

    [Fact]
    public async Task A_transfer_cannot_be_received_at_the_instant_it_was_dispatched()
    {
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            transfer = await RequestedAsync(manager, NewTransfer());
        }

        using (var staff = await LaterAsync(TimeSpan.FromHours(11)))
        {
            transfer = await ActedAsync(staff, transfer, "dispatch");
        }

        using var hamilton = await SignedInClientAsync(HamiltonStaffEmail);
        var response = await ActAsync(hamilton, transfer, "receive");

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains("Receive it after the dispatch time.", await response.Content.ReadAsStringAsync(Ct));
        Api.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(TransferStatus.Received, (await ActedAsync(hamilton, transfer, "receive")).Status);
    }

    [Fact]
    public async Task A_unit_under_repair_stays_under_repair_when_it_is_received()
    {
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            transfer = await RequestedAsync(manager, NewTransfer());
        }

        using (var staff = await LaterAsync(TimeSpan.FromHours(11)))
        {
            transfer = await ActedAsync(staff, transfer, "dispatch");
        }

        await SetStatusAsync(AucklandMinis[0], AssetStatus.UnderRepair);
        using var hamilton = await LaterAsync(TimeSpan.FromHours(1), HamiltonStaffEmail);
        transfer = await ActedAsync(hamilton, transfer, "receive");

        Assert.Equal(AssetStatus.UnderRepair, Assert.Single(transfer.Units).Status);
        Assert.Equal(World.Hamilton.Id, await BranchOfAsync(AucklandMinis[0]));
    }

    [Fact]
    public async Task Cancelling_releases_the_bookings_and_keeps_the_reason()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        var transfer = await RequestedAsync(manager, NewTransfer());

        transfer = await ActedAsync(manager, transfer, "cancel", new { reason = "  The truck is needed elsewhere " });

        Assert.Equal(TransferStatus.Cancelled, transfer.Status);
        Assert.Equal(("The truck is needed elsewhere", "north.manager"), (transfer.CancelReason, transfer.CancelledBy?.Name));
        Assert.Equal(Nz("2027-03-01T22:00"), transfer.CancelledAt);
        Assert.Empty(transfer.AllowedActions);
        Assert.Equal(BookingStatus.Released, Assert.Single(await TransferBookingsAsync()).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostTransferAsync(manager, NewTransfer())).StatusCode);
    }

    [Theory]
    [InlineData("cancel", "dispatch", "A cancelled transfer cannot be dispatched.")]
    [InlineData("cancel", "receive", "A cancelled transfer cannot be received.")]
    [InlineData("cancel", "cancel", "A cancelled transfer cannot be cancelled.")]
    [InlineData("receive", "receive", "A received transfer cannot be received.")]
    [InlineData("receive", "cancel", "A received transfer cannot be cancelled.")]
    [InlineData("dispatch", "cancel", "A transfer in transit cannot be cancelled.")]
    [InlineData("dispatch", "dispatch", "A transfer in transit cannot be dispatched.")]
    [InlineData(null, "receive", "A requested transfer cannot be received.")]
    public async Task Actions_its_status_does_not_allow_are_refused(string? after, string action, string reason)
    {
        TransferResponse transfer;
        using (var admin = await SignedInClientAsync(TestData.AdminEmail))
        {
            transfer = await RequestedAsync(admin, NewTransfer());
        }

        using var client = await LaterAsync(TimeSpan.FromHours(11), TestData.AdminEmail);
        if (after is "dispatch" or "receive")
        {
            transfer = await ActedAsync(client, transfer, "dispatch");
            Api.Time.Advance(TimeSpan.FromHours(1));
        }

        if (after is "receive" or "cancel")
        {
            transfer = await ActedAsync(client, transfer, after, after == "cancel" ? new { } : null);
        }

        var response = await ActAsync(client, transfer, action, action == "cancel" ? new { } : null);

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains(reason, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_request_repeated_with_its_key_makes_one_transfer()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        var key = Guid.NewGuid().ToString();

        var first = await (await PostTransferAsync(manager, NewTransfer(), key)).ReadOkJsonAsync<TransferResponse>(HttpStatusCode.Created);
        var again = await (await PostTransferAsync(manager, NewTransfer(), key)).ReadOkJsonAsync<TransferResponse>(HttpStatusCode.Created);

        Assert.Equal(first.Id, again.Id);
        Assert.Single(await TransferBookingsAsync());
    }

    [Fact]
    public async Task A_dispatch_repeated_with_its_key_answers_as_the_first_did()
    {
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            transfer = await RequestedAsync(manager, NewTransfer());
        }

        using var staff = await LaterAsync(TimeSpan.FromHours(11));
        var key = Guid.NewGuid().ToString();

        var first = await (await ActAsync(staff, transfer, "dispatch", key: key)).ReadOkJsonAsync<TransferResponse>();
        Api.Time.Advance(TimeSpan.FromMinutes(5));
        var again = await (await ActAsync(staff, transfer, "dispatch", key: key)).ReadOkJsonAsync<TransferResponse>();

        Assert.Equal((first.Version, first.DispatchedAt), (again.Version, again.DispatchedAt));
    }

    [Fact]
    public async Task Actions_need_the_current_version()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        var transfer = await RequestedAsync(manager, NewTransfer());
        var other = await RequestedAsync(manager, NewTransfer(assetIds: [AucklandMinis[1].Id]));
        var stale = transfer with { Version = other.Version };

        var missing = await SendAsync(manager, HttpMethod.Post, $"/api/transfers/{transfer.Id}/cancel", new { });
        var wrong = await ActAsync(manager, stale, "cancel", new { });

        await AssertProblem(missing, HttpStatusCode.PreconditionRequired, "VERSION_REQUIRED");
        await AssertProblem(wrong, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        Assert.Equal(TransferStatus.Requested, (await GetTransferAsync(manager, transfer.Id)).Status);
    }

    [Fact]
    public async Task The_list_filters_by_branch_direction_and_status_latest_dispatch_first()
    {
        var hamiltonMini = await Api.QueryAsync(db => db.Set<Asset>().Where(a => a.AssetTag == "EXC-0101").Select(a => a.Id).SingleAsync(Ct));
        using var manager = await ClientForAsync(Actor.OwnManager);
        var outgoing = await RequestedAsync(manager, NewTransfer());
        var incoming = await RequestedAsync(manager, NewTransfer(
            fromBranchId: World.Hamilton.Id, toBranchId: World.Auckland.Id, dispatchAt: "2027-03-04T09:00", arriveAt: "2027-03-05T12:00", assetIds: [hamiltonMini]));
        var cancelled = await RequestedAsync(manager, NewTransfer(dispatchAt: "2027-03-03T09:00", arriveAt: "2027-03-04T12:00", assetIds: [AucklandMinis[1].Id]));
        await ActedAsync(manager, cancelled, "cancel", new { });

        var all = await GetAsync<PagedResult<TransferSummary>>(manager, "/api/transfers");
        var outOfAuckland = await GetAsync<PagedResult<TransferSummary>>(manager, $"/api/transfers?branchId={World.Auckland.Id}&direction=Out");
        var intoAuckland = await GetAsync<PagedResult<TransferSummary>>(manager, $"/api/transfers?branchId={World.Auckland.Id}&direction=In");
        var requested = await GetAsync<PagedResult<TransferSummary>>(manager, $"/api/transfers?branchId={World.Auckland.Id}&direction=Out&status=Requested");

        Assert.Equal([incoming.Id, cancelled.Id, outgoing.Id], all.Items.Select(t => t.Id));
        Assert.Equal(3, all.Total);
        Assert.Equal([cancelled.Id, outgoing.Id], outOfAuckland.Items.Select(t => t.Id));
        Assert.Equal([incoming.Id], intoAuckland.Items.Select(t => t.Id));
        Assert.Equal([outgoing.Id], requested.Items.Select(t => t.Id));
        var summary = Assert.Single(intoAuckland.Items);
        Assert.Equal(("HAM01", "AKL01", 1), (summary.From.Code, summary.To.Code, summary.Units));
    }

    [Fact]
    public async Task Candidates_say_which_units_can_go_and_what_stops_the_others()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        var order = await ConfirmedAsync(manager, await CreateOrderAsync(manager, NewOrder()));
        var booked = order.Lines.Single().Assets.Single();
        await Api.CreateAssetAsync(Mini, World.Auckland, "EXC-0003", AssetStatus.Retired);

        var candidates = await GetAsync<List<TransferCandidate>>(
            manager, $"/api/transfers/candidates?branchId={World.Auckland.Id}&productId={Mini.Id}&dispatchAt={Tuesday9}");

        Assert.Equal(["EXC-0001", "EXC-0002"], candidates.Select(c => c.AssetTag));
        var stopped = Assert.Single(candidates, c => !c.CanGo);
        Assert.Equal(booked.AssetId, stopped.AssetId);
        Assert.Equal((BookingKind.Order, Nz(Tomorrow8)), (stopped.BlockedBy!.Kind, stopped.BlockedBy.StartAt));
        Assert.Equal(TimeSpan.FromHours(13), stopped.BlockedBy.BlockedUntil!.Value.Offset);
        Assert.Null(Assert.Single(candidates, c => c.CanGo).BlockedBy);
    }

    [Fact]
    public async Task A_unit_on_another_transfer_is_a_candidate_stopped_without_end()
    {
        using var manager = await ClientForAsync(Actor.OwnManager);
        await RequestedAsync(manager, NewTransfer());

        var candidates = await GetAsync<List<TransferCandidate>>(
            manager, $"/api/transfers/candidates?branchId={World.Auckland.Id}&productId={Mini.Id}&dispatchAt=2027-03-10T09:00");

        var stopped = Assert.Single(candidates, c => !c.CanGo);
        Assert.Equal((AucklandMinis[0].Id, BookingKind.Transfer, (DateTimeOffset?)null), (stopped.AssetId, stopped.BlockedBy!.Kind, stopped.BlockedBy.BlockedUntil));
    }

    private const string Tuesday8 = "2027-03-02T08:00";
}

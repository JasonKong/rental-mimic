using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>The branch board (M5-6).</summary>
public sealed class BoardTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Friday8 = "2027-03-05T08:00";
    private const string Friday17 = "2027-03-05T17:00";

    /// <summary>From the test clock's start, Monday 22:00 in Auckland, to Tuesday 08:00.</summary>
    private static readonly TimeSpan ToTuesday8 = TimeSpan.FromHours(10);

    private async Task<BranchBoard> BoardAsync(HttpClient client, string? date = null, int? branchId = null) =>
        await (await GetBoardAsync(client, date, branchId)).ReadOkJsonAsync<BranchBoard>();

    private Task<HttpResponseMessage> GetBoardAsync(HttpClient client, string? date = null, int? branchId = null) =>
        SendAsync(client, HttpMethod.Get, $"/api/branches/{branchId ?? World.Auckland.Id}/board" + (date is null ? string.Empty : $"?date={date}"));

    private static string[] Numbers(IEnumerable<BoardOrder> orders) => [.. orders.Select(o => o.Number)];

    private async Task<OrderResponse> ReservedAsync(HttpClient client, object? body = null) =>
        await ConfirmedAsync(client, await CreateOrderAsync(client, body ?? NewOrder()));

    [Fact]
    public async Task Lists_the_days_pickups_returns_and_quotes_about_to_expire()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var tuesday = await ReservedAsync(staff);
        var quote = await CreateOrderAsync(staff, NewOrder(customerId: Account.Id));
        var wednesday = await ReservedAsync(staff, NewOrder(pickupAt: "2027-03-03T08:00"));
        using (var admin = await SignedInClientAsync(TestData.AdminEmail))
        {
            await ReservedAsync(admin, NewOrder(branchId: World.Hamilton.Id));
        }

        var board = await BoardAsync(staff, "2027-03-02");
        var later = await BoardAsync(staff, "2027-03-13");
        var tooEarly = await BoardAsync(staff, "2027-03-12");

        Assert.Equal((new DateOnly(2027, 3, 2), "AKL01"), (board.Date, board.Branch.Code));
        var pickup = Assert.Single(board.Pickups);
        Assert.Equal((tuesday.Number, OrderStatus.Reserved, "Ana Lee", Nzd("621.00")), (pickup.Number, pickup.Status, pickup.CustomerName, pickup.Total));
        Assert.Equal(tuesday.PickupAt, pickup.PickupAt);
        Assert.Equal(["EXC-0001"], pickup.Units);
        Assert.Empty(board.Returns);
        Assert.Empty(board.ExpiringQuotes);
        Assert.Equal([wednesday.Number], Numbers((await BoardAsync(staff, "2027-03-03")).Pickups));
        Assert.Equal([quote.Number], Numbers(later.ExpiringQuotes));
        Assert.Equal(new DateOnly(2027, 3, 15), later.ExpiringQuotes[0].QuoteValidUntil);
        Assert.Empty(tooEarly.ExpiringQuotes);

        using var onTuesday = await LaterAsync(ToTuesday8);
        await CheckedOutAsync(onTuesday, tuesday);
        var today = await BoardAsync(onTuesday);
        var thursday = await BoardAsync(onTuesday, "2027-03-04");

        Assert.Equal(new DateOnly(2027, 3, 2), today.Date);
        Assert.Empty(today.Pickups);
        Assert.Equal([tuesday.Number], Numbers(thursday.Returns));
        Assert.Equal(OrderStatus.OnRent, thursday.Returns[0].Status);
        Assert.Empty(thursday.Overdue);
        Assert.Empty(thursday.Conflicts);
    }

    [Fact]
    public async Task An_overdue_unit_conflicts_with_a_booking_of_it_that_starts_within_a_day()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var onRent = await ReservedAsync(staff);
        var monday = await ReservedAsync(staff, NewOrder(pickupAt: "2027-03-08T08:00", returnAt: "2027-03-08T17:00"));
        Assert.Equal(["EXC-0001"], Tags(monday));
        using (var tuesday = await LaterAsync(ToTuesday8))
        {
            onRent = await CheckedOutAsync(tuesday, onRent);
        }

        using var thursday = await LaterAsync(TimeSpan.FromHours(58)); // Thursday 18:00, an hour overdue.
        var overdue = await BoardAsync(thursday);

        Assert.Equal([onRent.Number], Numbers(overdue.Overdue));
        Assert.Empty(overdue.Returns);
        Assert.Empty(overdue.Conflicts);

        using var sunday = await LaterAsync(TimeSpan.FromHours(63)); // Sunday 09:00; the next booking starts in 23 hours.
        var conflict = Assert.Single((await BoardAsync(sunday)).Conflicts);

        Assert.Equal(
            (BoardConflictKind.Overdue, AucklandMinis[0].Id, "EXC-0001", AssetStatus.InService, onRent.Id, onRent.Number),
            (conflict.Kind, conflict.AssetId, conflict.AssetTag, conflict.AssetStatus, conflict.OrderId, conflict.OrderNumber));
        Assert.Equal(
            new BoardBooking(BookingKind.Order, monday.PickupAt, monday.ReturnAt, monday.Id, monday.Number),
            conflict.Next);
    }

    [Fact]
    public async Task A_late_return_conflicts_with_the_booking_it_overlaps_until_its_turnaround_ends()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var onRent = await ReservedAsync(staff);
        var friday = await ReservedAsync(staff, NewOrder(pickupAt: Friday8, returnAt: Friday17));
        using (var tuesday = await LaterAsync(ToTuesday8))
        {
            onRent = await CheckedOutAsync(tuesday, onRent);
        }

        using var nine = await LaterAsync(TimeSpan.FromHours(73)); // Friday 09:00, after the next pickup.
        var started = Assert.Single((await BoardAsync(nine)).Conflicts);
        Assert.Equal((BoardConflictKind.Overdue, friday.Id), (started.Kind, started.Next?.OrderId));

        using var ten = await LaterAsync(TimeSpan.FromHours(1));
        var returned = await CheckedInAsync(ten, onRent);
        var late = Assert.Single((await BoardAsync(ten)).Conflicts);

        Assert.Equal(
            (BoardConflictKind.LateReturn, "EXC-0001", returned.Id, friday.Number),
            (late.Kind, late.AssetTag, late.OrderId, late.Next?.OrderNumber));
        Assert.Empty((await BoardAsync(ten)).Overdue);

        using var eleven = await LaterAsync(TimeSpan.FromHours(1)); // The mini's hour of turnaround is over.
        Assert.Empty((await BoardAsync(eleven)).Conflicts);
    }

    [Fact]
    public async Task Conflicts_look_at_each_unit_of_an_order_returned_in_parts()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var onRent = await ReservedAsync(staff, NewOrder(lines: (Mini.Id, 2)));
        var friday = await ReservedAsync(staff, NewOrder(pickupAt: Friday8, returnAt: Friday17, lines: (Mini.Id, 2)));
        using (var tuesday = await LaterAsync(ToTuesday8))
        {
            onRent = await CheckedOutAsync(tuesday, onRent);
        }

        using var nine = await LaterAsync(TimeSpan.FromHours(73)); // Friday 09:00, after the next pickup.
        Assert.Equal(
            [(BoardConflictKind.Overdue, "EXC-0001"), (BoardConflictKind.Overdue, "EXC-0002")],
            (await BoardAsync(nine)).Conflicts.Select(c => (c.Kind, c.AssetTag)).Order());

        await SendAsync(
            nine,
            HttpMethod.Post,
            $"/api/orders/{onRent.Id}/check-in",
            new { units = new[] { new { assetId = AucklandMinis[0].Id, condition = ReturnCondition.Good } } },
            IfMatch(onRent));
        var board = await BoardAsync(nine);

        Assert.Equal(
            [(BoardConflictKind.Overdue, "EXC-0002"), (BoardConflictKind.LateReturn, "EXC-0001")],
            board.Conflicts.Select(c => (c.Kind, c.AssetTag)).OrderBy(c => c.AssetTag != "EXC-0002"));
        Assert.All(board.Conflicts, c => Assert.Equal((onRent.Id, friday.Id), (c.OrderId, c.Next?.OrderId)));
        Assert.Equal([onRent.Number], Numbers(board.Overdue));

        using var ten = await LaterAsync(TimeSpan.FromHours(1)); // EXC-0001's hour of turnaround is over.
        var still = Assert.Single((await BoardAsync(ten)).Conflicts);
        Assert.Equal((BoardConflictKind.Overdue, "EXC-0002"), (still.Kind, still.AssetTag));
    }

    [Fact]
    public async Task A_late_return_with_the_longest_turnaround_conflicts_until_the_week_is_over()
    {
        await Api.QueryAsync(db => db.Set<Product>().Where(p => p.Id == Mini.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.TurnaroundMinutes, CatalogueRules.MaxTurnaroundMinutes), Ct));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var onRent = await ReservedAsync(staff);

        // Both minis a week and a day after the planned return, so EXC-0001 is among them.
        var nextWeek = await ReservedAsync(staff, NewOrder(pickupAt: "2027-03-12T08:00", returnAt: "2027-03-12T17:00", lines: (Mini.Id, 2)));
        using (var tuesday = await LaterAsync(ToTuesday8))
        {
            onRent = await CheckedOutAsync(tuesday, onRent);
        }

        using (var friday = await LaterAsync(TimeSpan.FromHours(73))) // Friday 09:00, 16 hours late.
        {
            await CheckedInAsync(friday, onRent);
        }

        // Friday a week later, 07:00: EXC-0001 is blocked until 09:00, past the 08:00 pickup.
        using var almost = await LaterAsync(TimeSpan.FromHours(7 * 24 - 2));
        var late = Assert.Single((await BoardAsync(almost)).Conflicts);
        Assert.Equal(
            (BoardConflictKind.LateReturn, "EXC-0001", onRent.Id, nextWeek.Id),
            (late.Kind, late.AssetTag, late.OrderId, late.Next?.OrderId));

        using var over = await LaterAsync(TimeSpan.FromHours(3));
        Assert.Empty((await BoardAsync(over)).Conflicts);
    }

    [Fact]
    public async Task A_reserved_unit_out_of_service_is_a_conflict()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        await SetStatusAsync(AucklandMinis[0], AssetStatus.UnderRepair);

        var conflict = Assert.Single((await BoardAsync(staff, "2027-03-20")).Conflicts);

        Assert.Equal(
            new BoardConflict(BoardConflictKind.OutOfService, AucklandMinis[0].Id, "EXC-0001", AssetStatus.UnderRepair, reserved.Id, reserved.Number, null),
            conflict);
    }

    [Fact]
    public async Task The_default_date_is_today_at_the_branch()
    {
        Api.Time.Advance(TimeSpan.FromHours(3)); // 12:00 UTC: Tuesday 01:00 in Auckland, Monday 23:00 in Sydney.
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var auckland = await BoardAsync(admin);
        var sydney = await BoardAsync(admin, branchId: World.Sydney.Id);

        Assert.Equal((new DateOnly(2027, 3, 2), TimeSpan.FromHours(13)), (auckland.Date, auckland.At.Offset));
        Assert.Equal((new DateOnly(2027, 3, 1), TimeSpan.FromHours(11)), (sydney.Date, sydney.At.Offset));
    }

    [Fact]
    public async Task Staff_see_only_their_branchs_board()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        await AssertProblem(await GetBoardAsync(staff, branchId: World.Hamilton.Id), HttpStatusCode.Forbidden, "FORBIDDEN");
        await AssertProblem(await GetBoardAsync(staff, branchId: 999_999), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(await GetBoardAsync(staff, date: "2027-02-30"), HttpStatusCode.BadRequest, "BAD_REQUEST");
    }
}

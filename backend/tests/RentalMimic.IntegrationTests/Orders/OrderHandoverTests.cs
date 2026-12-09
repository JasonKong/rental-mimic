using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>Checking orders out, checking them in and closing them (M5-5).</summary>
public sealed class OrderHandoverTests(ApiFactory api) : OrderTestBase(api)
{
    /// <summary>From the test clock's start, Monday 22:00 in Auckland, to Tuesday 08:00, the default pickup.</summary>
    private static readonly TimeSpan ToPickup = TimeSpan.FromHours(10);

    /// <summary>From Tuesday 08:00 to Thursday 17:00, the default return.</summary>
    private static readonly TimeSpan ToReturn = TimeSpan.FromHours(57);

    private static readonly TimeSpan Auckland = TimeSpan.FromHours(13);

    private static Task<HttpResponseMessage> CheckOutAsync(HttpClient client, OrderResponse order, params (int AssetId, string Tag)[] units) =>
        SendAsync(
            client,
            HttpMethod.Post,
            $"/api/orders/{order.Id}/check-out",
            new { units = units.Select(u => new { assetId = u.AssetId, assetTag = u.Tag }).ToArray() },
            IfMatch(order));

    private static Task<HttpResponseMessage> CheckInAsync(
        HttpClient client, OrderResponse order, params (int AssetId, ReturnCondition Condition, string? Note)[] units) =>
        SendAsync(
            client,
            HttpMethod.Post,
            $"/api/orders/{order.Id}/check-in",
            new { units = units.Select(u => new { assetId = u.AssetId, condition = u.Condition, note = u.Note }).ToArray() },
            IfMatch(order));

    private static Task<HttpResponseMessage> CloseAsync(HttpClient client, OrderResponse order, string? key = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{order.Id}/close", null, IfMatch(order), key);

    private static async Task<string> FieldErrorAsync(HttpResponseMessage response, string field)
    {
        await AssertFieldError(response, field);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString()!;
    }

    private async Task<OrderResponse> ReservedAsync(HttpClient client, object? body = null) =>
        await ConfirmedAsync(client, await CreateOrderAsync(client, body ?? NewOrder()));

    private Task<AssetStatus> StatusOfAsync(Asset asset) =>
        Api.QueryAsync(db => db.Set<Asset>().Where(a => a.Id == asset.Id).Select(a => a.Status).SingleAsync(Ct));

    [Fact]
    public async Task The_whole_rental_runs_from_quote_to_close()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        using var tuesday = await LaterAsync(ToPickup);

        var onRent = await CheckedOutAsync(tuesday, reserved);

        Assert.Equal(OrderStatus.OnRent, onRent.Status);
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 8, 0, 0, Auckland), onRent.ActualPickupAt);
        Assert.Equal(onRent.ActualPickupAt, Assert.Single(onRent.Lines.Single().Assets).PickedUpAt);
        Assert.Equal([OrderAction.CheckIn], onRent.AllowedActions);

        using var thursday = await LaterAsync(ToReturn);
        var returned = await CheckedInAsync(thursday, onRent);

        Assert.Equal(OrderStatus.Returned, returned.Status);
        Assert.Equal(new DateTimeOffset(2027, 3, 4, 17, 0, 0, Auckland), returned.ActualReturnAt);
        var unit = Assert.Single(returned.Lines.Single().Assets);
        Assert.Equal((returned.ActualReturnAt, ReturnCondition.Good, (string?)null), (unit.ReturnedAt, unit.ReturnCondition, unit.ReturnNote));
        Assert.Equal(Nzd("621.00"), returned.Total);
        Assert.Equal([OrderAction.Close], returned.AllowedActions);

        var paid = await PaidInFullAsync(thursday, returned);
        var closed = await (await CloseAsync(thursday, paid)).ReadOkJsonAsync<OrderResponse>();

        Assert.Equal(OrderStatus.Closed, closed.Status);
        Assert.Empty(closed.AllowedActions);
        Assert.Equal(Nzd("621.00"), closed.Total);
        var events = await EventsAsync(closed.Id);
        Assert.Equal(
            [OrderEventType.Created, OrderEventType.Confirmed, OrderEventType.CheckedOut, OrderEventType.CheckedIn, OrderEventType.PaymentTaken, OrderEventType.Closed],
            events.Select(e => e.Type));
        Assert.Equal("""{"units":["EXC-0001"]}""", events[2].Data);
        Assert.Equal("""{"total":{"amount":"621.00","currency":"NZD"},"units":["EXC-0001"]}""", events[3].Data);
        Assert.Equal(OrderEventType.PaymentTaken, events[4].Type);
        Assert.Equal("""{"total":{"amount":"621.00","currency":"NZD"}}""", events[5].Data);
        var booking = Assert.Single(await BookingsAsync());
        Assert.Equal((BookingStatus.Active, returned.ActualReturnAt!.Value), (booking.Status, booking.EndAt));
    }

    [Fact]
    public async Task An_order_is_checked_out_no_earlier_than_its_pickup_date()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);

        var response = await CheckOutAsync(staff, reserved, (AucklandMinis[0].Id, "EXC-0001"));

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains("The order can be checked out from 2 Mar 2027.", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(OrderStatus.Reserved, (await GetOrderAsync(staff, reserved.Id)).Status);
    }

    [Fact]
    public async Task Another_tag_swaps_in_that_unit()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        using var tuesday = await LaterAsync(ToPickup);

        var order = await (await CheckOutAsync(tuesday, reserved, (AucklandMinis[0].Id, " exc-0002 "))).ReadOkJsonAsync<OrderResponse>();

        Assert.Equal(["EXC-0002"], Tags(order));
        Assert.Equal(order.ActualPickupAt, order.Lines.Single().Assets.Single().PickedUpAt);
        var bookings = await BookingsAsync();
        Assert.Equal(
            [(AucklandMinis[0].Id, BookingStatus.Released), (AucklandMinis[1].Id, BookingStatus.Active)],
            bookings.Select(b => (b.AssetId, b.Status)));
        Assert.Equal((order.Lines.Single().Id, reserved.PickupAt, reserved.ReturnAt), (bookings[1].OrderLineId, bookings[1].StartAt, bookings[1].EndAt));
        Assert.Equal(
            """{"units":["EXC-0002"],"swaps":[{"from":"EXC-0001","to":"EXC-0002"}]}""",
            (await EventsAsync(order.Id))[^1].Data);
    }

    [Theory]
    [InlineData("EXC-9999", null, "No asset has this tag.")]
    [InlineData("LDR-0001", null, "LDR-0001 is not a unit of EXC-17.")]
    [InlineData("EXC-0101", null, "EXC-0101 is at another branch.")]
    [InlineData("EXC-0002", AssetStatus.UnderRepair, "EXC-0002 is under repair; swap in another unit.")]
    [InlineData("EXC-0002", AssetStatus.Retired, "EXC-0002 is retired; swap in another unit.")]
    public async Task A_tag_that_cannot_go_out_is_refused(string tag, AssetStatus? status, string message)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        if (status is { } set)
        {
            await SetStatusAsync(AucklandMinis[1], set);
        }

        using var tuesday = await LaterAsync(ToPickup);

        var response = await CheckOutAsync(tuesday, reserved, (AucklandMinis[0].Id, tag));

        Assert.Equal(message, await FieldErrorAsync(response, "units[0].assetTag"));
        var order = await GetOrderAsync(tuesday, reserved.Id);
        Assert.Equal((OrderStatus.Reserved, reserved.Version), (order.Status, order.Version));
        Assert.Equal(BookingStatus.Active, Assert.Single(await BookingsAsync()).Status);
    }

    [Fact]
    public async Task A_unit_booked_for_another_order_cannot_be_swapped_in()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        var other = await ReservedAsync(staff);
        Assert.Equal(["EXC-0002"], Tags(other));
        using var tuesday = await LaterAsync(ToPickup);

        var response = await CheckOutAsync(tuesday, reserved, (AucklandMinis[0].Id, "EXC-0002"));

        Assert.Equal("EXC-0002 is not free for this order's period.", await FieldErrorAsync(response, "units[0].assetTag"));
        Assert.Equal(["EXC-0001"], Tags(await GetOrderAsync(tuesday, reserved.Id)));
        Assert.All(await BookingsAsync(), b => Assert.Equal(BookingStatus.Active, b.Status));
    }

    [Fact]
    public async Task A_unit_under_repair_must_be_swapped()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        await SetStatusAsync(AucklandMinis[0], AssetStatus.UnderRepair);
        using var tuesday = await LaterAsync(ToPickup);

        var refused = await CheckOutAsync(tuesday, reserved, (AucklandMinis[0].Id, "EXC-0001"));
        var swapped = await CheckOutAsync(tuesday, reserved, (AucklandMinis[0].Id, "EXC-0002"));

        Assert.Equal("EXC-0001 is under repair; swap in another unit.", await FieldErrorAsync(refused, "units[0].assetTag"));
        Assert.Equal(["EXC-0002"], Tags(await swapped.ReadOkJsonAsync<OrderResponse>()));
    }

    [Fact]
    public async Task Every_unit_is_checked_out_once()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff, NewOrder(lines: (Mini.Id, 2)));
        using var tuesday = await LaterAsync(ToPickup);
        var (first, second) = (AucklandMinis[0].Id, AucklandMinis[1].Id);

        var missing = await CheckOutAsync(tuesday, reserved, (first, "EXC-0001"));
        var stranger = await CheckOutAsync(tuesday, reserved, (first, "EXC-0001"), (second, "EXC-0002"), (AucklandLoader.Id, "LDR-0001"));
        var twice = await CheckOutAsync(tuesday, reserved, (first, "EXC-0001"), (first, "EXC-0002"));
        var sameTag = await CheckOutAsync(tuesday, reserved, (first, "EXC-0001"), (second, "exc-0001"));

        Assert.Equal("Check out every unit: EXC-0002 is missing.", await FieldErrorAsync(missing, "units"));
        Assert.Equal("This unit is not on the order.", await FieldErrorAsync(stranger, "units[2].assetId"));
        Assert.Equal("This unit is already listed.", await FieldErrorAsync(twice, "units[1].assetId"));
        Assert.Equal("This tag is already listed.", await FieldErrorAsync(sameTag, "units[1].assetTag"));
        Assert.Equal(OrderStatus.Reserved, (await GetOrderAsync(tuesday, reserved.Id)).Status);
    }

    [Fact]
    public async Task Exchanging_tags_within_a_line_swaps_nothing()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff, NewOrder(lines: (Mini.Id, 2)));
        using var tuesday = await LaterAsync(ToPickup);

        var order = await (await CheckOutAsync(tuesday, reserved, (AucklandMinis[0].Id, "EXC-0002"), (AucklandMinis[1].Id, "EXC-0001")))
            .ReadOkJsonAsync<OrderResponse>();

        Assert.Equal(OrderStatus.OnRent, order.Status);
        Assert.Equal(["EXC-0001", "EXC-0002"], Tags(order).Order());
        Assert.All(await BookingsAsync(), b => Assert.Equal(BookingStatus.Active, b.Status));
        Assert.Equal("""{"units":["EXC-0001","EXC-0002"]}""", (await EventsAsync(order.Id))[^1].Data);
    }

    [Fact]
    public async Task A_damaged_unit_needs_a_note_and_goes_under_repair()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var thursday = await LaterAsync(ToReturn);
        var unit = AucklandMinis[0].Id;

        var noNote = await CheckInAsync(thursday, onRent, (unit, ReturnCondition.Damaged, "  "));
        var order = await (await CheckInAsync(thursday, onRent, (unit, ReturnCondition.Damaged, " Bent bucket teeth "))).ReadOkJsonAsync<OrderResponse>();

        Assert.Equal("Describe the damage.", await FieldErrorAsync(noNote, "units[0].note"));
        var returned = order.Lines.Single().Assets.Single();
        Assert.Equal((ReturnCondition.Damaged, "Bent bucket teeth", AssetStatus.UnderRepair), (returned.ReturnCondition, returned.ReturnNote, returned.AssetStatus));
        Assert.Equal(AssetStatus.UnderRepair, await StatusOfAsync(AucklandMinis[0]));
        var change = Assert.Single(await Api.QueryAsync(db => db.Set<AssetStatusChange>().ToListAsync(Ct)));
        Assert.Equal(
            (AucklandMinis[0].Id, AssetStatus.InService, AssetStatus.UnderRepair, $"Returned damaged on {order.Number}: Bent bucket teeth"),
            (change.AssetId, change.FromStatus, change.ToStatus, change.Reason));
        Assert.Equal(
            """{"total":{"amount":"621.00","currency":"NZD"},"units":["EXC-0001"],"damaged":["EXC-0001"]}""",
            (await EventsAsync(order.Id))[^1].Data);
    }

    [Fact]
    public async Task An_early_return_is_priced_on_the_actual_period_and_frees_the_unit()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff, NewOrder(lines: (Loader.Id, 1)));
        Assert.Equal(Nzd("450.00"), reserved.Subtotal);
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var eleven = await LaterAsync(TimeSpan.FromHours(3));
        var later = await CreateOrderAsync(eleven, NewOrder(pickupAt: "2027-03-02T12:00", returnAt: "2027-03-02T16:00", lines: (Loader.Id, 1)));
        await AssertProblem(await ConfirmAsync(eleven, later), HttpStatusCode.Conflict, "NOT_AVAILABLE");

        var order = await CheckedInAsync(eleven, onRent);

        var line = order.Lines.Single();
        Assert.Equal((true, 0, true), (line.IsHalfDay, line.ChargeableDays, line.MinimumChargeApplied));
        Assert.Equal((Nzd("90.00"), Nzd("100.00")), (line.RentalCharge, line.Gross));
        Assert.Equal((Nzd("100.00"), Nzd("115.00")), (order.Subtotal, order.Total));
        var booking = Assert.Single(await BookingsAsync());
        var back = new DateTimeOffset(2027, 3, 2, 11, 0, 0, Auckland);
        Assert.Equal((back, back.AddMinutes(30)), (booking.EndAt, booking.BlockedUntil));
        Assert.Equal(OrderStatus.Reserved, (await ConfirmedAsync(eleven, later)).Status);
    }

    [Fact]
    public async Task A_late_return_is_charged_and_keeps_the_unit_booked_over_a_later_order()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        var friday = await ReservedAsync(staff, NewOrder(pickupAt: "2027-03-05T08:00", returnAt: "2027-03-05T17:00"));
        Assert.Equal(["EXC-0001"], Tags(friday));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var late = await LaterAsync(ToReturn + TimeSpan.FromHours(17)); // Friday 10:00.

        var order = await CheckedInAsync(late, onRent);

        Assert.Equal((4, Nzd("720.00")), (order.Lines.Single().ChargeableDays, order.Subtotal));
        var bookings = await BookingsAsync();
        var back = new DateTimeOffset(2027, 3, 5, 10, 0, 0, Auckland);
        Assert.Equal((back, back.AddHours(1)), (bookings[0].EndAt, bookings[0].BlockedUntil));
        Assert.True(bookings[0].BlockedUntil > bookings[1].StartAt, "The late return overlaps the next booking.");
        Assert.All(bookings, b => Assert.Equal(BookingStatus.Active, b.Status));
    }

    [Fact]
    public async Task Check_in_prices_with_the_snapshot_after_the_price_list_changed()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        await Api.QueryAsync(db => db.Set<PriceRate>()
            .Where(r => r.PriceListId == NorthList.Id && r.ProductId == Mini.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.DayRate, 200m), Ct));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var thursday = await LaterAsync(ToReturn);

        var order = await CheckedInAsync(thursday, onRent);

        Assert.Equal(Nzd("540.00"), order.Subtotal);
        Assert.Equal(Nzd("180.00"), order.Lines.Single().Rates.DayRate);
    }

    [Fact]
    public async Task Check_in_prices_a_snapshot_written_before_M9_as_before()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        const string BeforeM9 = """{"halfDayRate":null,"dayRate":180,"weekRate":720,"monthRate":2160,"minimumCharge":0}""";
        await Api.QueryAsync(db => db.Set<OrderLine>()
            .Where(l => l.OrderId == reserved.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.RatesSnapshot, BeforeM9), Ct));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var thursday = await LaterAsync(ToReturn);

        var order = await CheckedInAsync(thursday, onRent);

        Assert.Equal(Nzd("540.00"), order.Subtotal);
        Assert.Equal(
            (AppliedRate.Standard, (Money?)null, (Money?)null),
            (order.Lines.Single().Rate, order.Lines.Single().Rates.WeekendRate, order.Lines.Single().Rates.LongTermRate));
    }

    [Fact]
    public async Task An_order_keeps_the_weekend_rate_in_its_snapshot_and_its_line_says_it_applied()
    {
        await Api.QueryAsync(db => db.Set<PriceRate>()
            .Where(r => r.PriceListId == NorthList.Id && r.ProductId == Mini.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.WeekendRate, 400m), Ct));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        // Friday 5 March 12:00 to Monday 8 March 12:00, inside one weekend window.
        var order = await CreateOrderAsync(staff, NewOrder(pickupAt: "2027-03-05T12:00", returnAt: "2027-03-08T12:00"));

        var line = order.Lines.Single();
        Assert.Equal((AppliedRate.Weekend, Nzd("400.00"), Nzd("400.00")), (line.Rate, line.Rates.WeekendRate, line.RentalCharge));
        Assert.Equal(AppliedRate.Weekend, Assert.Single(line.Parts).Rate);
        Assert.Equal(Nzd("400.00"), order.Subtotal);
    }

    [Fact]
    public async Task An_order_keeps_the_long_term_rate_in_its_snapshot_and_its_line_says_it_applied()
    {
        await Api.QueryAsync(db => db.Set<PriceRate>()
            .Where(r => r.PriceListId == NorthList.Id && r.ProductId == Mini.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LongTermRate, 1800m), Ct));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        // Tuesday 2 March 08:00 to Tuesday 1 June 09:00: 91 chargeable days.
        var order = await CreateOrderAsync(staff, NewOrder(returnAt: "2027-06-01T09:00"));

        var line = order.Lines.Single();
        Assert.Equal((AppliedRate.LongTerm, Nzd("1800.00"), Nzd("6120.00")), (line.Rate, line.Rates.LongTermRate, line.RentalCharge));
        Assert.Equal([ChargeUnit.LongTermMonth, ChargeUnit.Week], line.Units.Select(u => u.Unit));
    }

    [Fact]
    public async Task Every_unit_is_checked_in_once()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff, NewOrder(lines: (Mini.Id, 2)));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var thursday = await LaterAsync(ToReturn);
        var (first, second) = (AucklandMinis[0].Id, AucklandMinis[1].Id);

        var none = await CheckInAsync(thursday, onRent);
        var stranger = await CheckInAsync(
            thursday, onRent, (first, ReturnCondition.Good, null), (second, ReturnCondition.Good, null), (AucklandLoader.Id, ReturnCondition.Good, null));
        var twice = await CheckInAsync(thursday, onRent, (first, ReturnCondition.Good, null), (first, ReturnCondition.Good, null));
        var partly = await (await CheckInAsync(thursday, onRent, (first, ReturnCondition.Good, null))).ReadOkJsonAsync<OrderResponse>();
        var again = await CheckInAsync(thursday, partly, (second, ReturnCondition.Good, null), (first, ReturnCondition.Good, null));

        await AssertFieldError(none, "units");
        Assert.Equal("This unit is not on the order.", await FieldErrorAsync(stranger, "units[2].assetId"));
        Assert.Equal("This unit is already listed.", await FieldErrorAsync(twice, "units[1].assetId"));
        Assert.Equal("EXC-0001 is already back.", await FieldErrorAsync(again, "units[1].assetId"));
        var order = await GetOrderAsync(thursday, reserved.Id);
        Assert.Equal((OrderStatus.OnRent, (DateTimeOffset?)null), (order.Status, order.ActualReturnAt));
        Assert.Equal([true, false], order.Lines.Single().Assets.Select(a => a.ReturnedAt is not null));
    }

    [Fact]
    public async Task A_return_in_two_steps_keeps_the_order_on_rent_until_the_last_unit_is_back()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff, NewOrder(lines: (Mini.Id, 2)));
        Assert.Equal(Nzd("1242.00"), reserved.Total);
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        var (first, second) = (AucklandMinis[0].Id, AucklandMinis[1].Id);
        using var wednesday = await LaterAsync(TimeSpan.FromHours(28)); // Wednesday 12:00.
        var noon = new DateTimeOffset(2027, 3, 3, 12, 0, 0, Auckland);

        var partly = await (await CheckInAsync(wednesday, onRent, (first, ReturnCondition.Good, null))).ReadOkJsonAsync<OrderResponse>();

        Assert.Equal((OrderStatus.OnRent, (DateTimeOffset?)null), (partly.Status, partly.ActualReturnAt));
        Assert.Equal([OrderAction.CheckIn], partly.AllowedActions);
        var units = partly.Lines.Single().Assets;
        Assert.Equal([noon, null], units.Select(u => u.ReturnedAt));
        Assert.Equal([ReturnCondition.Good, null], units.Select(u => u.ReturnCondition));
        var line = partly.Lines.Single();
        Assert.Equal(2, line.Parts.Count);
        Assert.Equal((1, "EXC-0001", noon), (line.Parts[0].Quantity, line.Parts[0].AssetTags.Single(), line.Parts[0].ReturnedAt));
        Assert.Equal((1, "EXC-0002", (DateTimeOffset?)null), (line.Parts[1].Quantity, line.Parts[1].AssetTags.Single(), line.Parts[1].ReturnedAt));
        Assert.Equal((false, 2, Nzd("360.00")), (line.Parts[0].IsHalfDay, line.Parts[0].ChargeableDays, line.Parts[0].Gross));
        Assert.Equal((false, 3, Nzd("540.00")), (line.Parts[1].IsHalfDay, line.Parts[1].ChargeableDays, line.Parts[1].Gross));
        Assert.Equal((3, Nzd("180.00"), Nzd("900.00")), (line.ChargeableDays, line.Rates.DayRate, line.Gross));
        Assert.Equal((Nzd("900.00"), Nzd("1035.00")), (partly.Subtotal, partly.Total));
        var bookings = await BookingsAsync();
        Assert.Equal([first, second], bookings.Select(b => b.AssetId));
        Assert.Equal((noon, noon.AddHours(1)), (bookings[0].EndAt, bookings[0].BlockedUntil));
        Assert.Equal(reserved.ReturnAt, bookings[1].EndAt);
        Assert.All(bookings, b => Assert.Equal(BookingStatus.Active, b.Status));

        using var thursday = await LaterAsync(ToReturn - TimeSpan.FromHours(28));
        var returned = await (await CheckInAsync(thursday, partly, (second, ReturnCondition.Good, null))).ReadOkJsonAsync<OrderResponse>();

        Assert.Equal((OrderStatus.Returned, reserved.ReturnAt), (returned.Status, returned.ActualReturnAt));
        Assert.Equal([OrderAction.Close], returned.AllowedActions);
        Assert.Equal([noon, reserved.ReturnAt], returned.Lines.Single().Assets.Select(u => u.ReturnedAt));
        Assert.Equal([Nzd("360.00"), Nzd("540.00")], returned.Lines.Single().Parts.Select(p => p.Gross));
        Assert.Equal((Nzd("900.00"), Nzd("1035.00")), (returned.Subtotal, returned.Total));
        Assert.Equal(reserved.ReturnAt, (await BookingsAsync())[1].EndAt);
        var events = (await EventsAsync(returned.Id)).Where(e => e.Type == OrderEventType.CheckedIn).ToList();
        Assert.Equal(
            [(OrderStatus.OnRent, OrderStatus.OnRent), (OrderStatus.OnRent, OrderStatus.Returned)],
            events.Select(e => (e.FromStatus!.Value, e.ToStatus)));
        Assert.Equal(
            [
                """{"total":{"amount":"1035.00","currency":"NZD"},"units":["EXC-0001"]}""",
                """{"total":{"amount":"1035.00","currency":"NZD"},"units":["EXC-0002"]}""",
            ],
            events.Select(e => e.Data));
    }

    [Fact]
    public async Task A_unit_still_out_after_the_return_time_is_priced_to_its_check_in()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff, NewOrder(lines: (Mini.Id, 2)));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var friday = await LaterAsync(ToReturn + TimeSpan.FromHours(17)); // Friday 10:00, 17 hours late.

        var partly = await (await CheckInAsync(friday, onRent, (AucklandMinis[1].Id, ReturnCondition.Good, null))).ReadOkJsonAsync<OrderResponse>();

        var line = partly.Lines.Single();
        Assert.Equal(["EXC-0002", "EXC-0001"], line.Parts.Select(p => p.AssetTags.Single()));
        Assert.Equal([4, 4], line.Parts.Select(p => p.ChargeableDays));
        Assert.Equal((Nzd("1440.00"), OrderStatus.OnRent), (partly.Subtotal, partly.Status));
    }

    [Fact]
    public async Task Check_in_comes_after_the_check_out_time()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);

        var response = await CheckInAsync(tuesday, onRent, (AucklandMinis[0].Id, ReturnCondition.Good, null));

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Theory]
    [InlineData("check-in")]
    [InlineData("close")]
    public async Task Actions_wait_for_their_status(string action)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);

        var response = action == "close"
            ? await CloseAsync(staff, reserved)
            : await CheckInAsync(staff, reserved, (AucklandMinis[0].Id, ReturnCondition.Good, null));

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains(
            action == "close" ? "A reserved order cannot be closed." : "A reserved order cannot be checked in.",
            await response.Content.ReadAsStringAsync(Ct),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repeating_a_check_out_or_a_close_with_its_key_does_not_run_it_again()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ReservedAsync(staff);
        using var tuesday = await LaterAsync(ToPickup);
        var key = Guid.NewGuid().ToString();

        var first = await SendAsync(tuesday, HttpMethod.Post, $"/api/orders/{reserved.Id}/check-out", AsAllocated(reserved), IfMatch(reserved), key);
        var again = await SendAsync(tuesday, HttpMethod.Post, $"/api/orders/{reserved.Id}/check-out", AsAllocated(reserved), IfMatch(reserved), key);

        var onRent = await first.ReadOkJsonAsync<OrderResponse>();
        Assert.Equal(onRent.Version, (await again.ReadOkJsonAsync<OrderResponse>()).Version);

        using var thursday = await LaterAsync(ToReturn);
        var returned = await PaidInFullAsync(thursday, await CheckedInAsync(thursday, onRent));
        var closeKey = Guid.NewGuid().ToString();
        var closed = await (await CloseAsync(thursday, returned, closeKey)).ReadOkJsonAsync<OrderResponse>();
        var closedAgain = await (await CloseAsync(thursday, returned, closeKey)).ReadOkJsonAsync<OrderResponse>();

        Assert.Equal(closed.Version, closedAgain.Version);
        Assert.Equal(1, (await EventsAsync(reserved.Id)).Count(e => e.Type == OrderEventType.CheckedOut));
        Assert.Equal(1, (await EventsAsync(reserved.Id)).Count(e => e.Type == OrderEventType.Closed));
    }
}

using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>Confirming, editing and cancelling orders (M5-4).</summary>
public sealed class OrderActionTests(ApiFactory api) : OrderTestBase(api)
{
    private async Task<HoldResponse> HoldAsync(HttpClient client, int quantity) =>
        await (await client.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Mini.Id, quantity, startAt = Tomorrow8, endAt = Thursday17 }))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);


    [Fact]
    public async Task Confirming_allocates_units_and_prices_with_the_list_that_applies_now()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(client, NewOrder());
        await Api.CreatePriceListAsync(
            "North from March", World.North, new DateOnly(2027, 3, 2), rates: [PricingTestData.Rate(Mini, 200), PricingTestData.Rate(Loader, 150)]);

        var response = await ConfirmAsync(client, quote);

        var order = await response.ReadOkJsonAsync<OrderResponse>();
        Assert.Equal(IfMatch(order), response.Headers.ETag?.ToString());
        Assert.NotEqual(quote.Version, order.Version);
        Assert.Equal(OrderStatus.Reserved, order.Status);
        Assert.Equal(("North from March", Nzd("200.00"), Nzd("690.00")), (order.PriceList.Name, order.Lines.Single().Rates.DayRate, order.Total));
        Assert.Equal(["EXC-0001"], Tags(order));
        Assert.Equal([OrderAction.Edit, OrderAction.Cancel], order.AllowedActions);
        var booking = Assert.Single(await BookingsAsync());
        Assert.Equal(
            (AucklandMinis[0].Id, BookingKind.Order, BookingStatus.Active, (int?)order.Lines.Single().Id),
            (booking.AssetId, booking.Kind, booking.Status, booking.OrderLineId));
        Assert.Equal((order.PickupAt, order.ReturnAt, order.ReturnAt.AddHours(1)), (booking.StartAt, booking.EndAt, booking.BlockedUntil));
        var confirmed = (await EventsAsync(order.Id))[^1];
        Assert.Equal((OrderEventType.Confirmed, OrderStatus.Quote, OrderStatus.Reserved), (confirmed.Type, confirmed.FromStatus, confirmed.ToStatus));
        Assert.Equal("""{"total":{"amount":"690.00","currency":"NZD"},"units":["EXC-0001"]}""", confirmed.Data);
    }

    [Fact]
    public async Task Confirming_fails_cleanly_when_the_units_have_gone()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(lines: [(Loader.Id, 1), (Mini.Id, 2)]));
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        await HoldAsync(manager, 1);

        var response = await ConfirmAsync(staff, quote);

        await AssertProblem(response, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Only 1 of the 2 EXC-17 asked for is free.", problem.RootElement.GetProperty("detail").GetString());
        Assert.Equal((Mini.Id, 1), (problem.RootElement.GetProperty("productId").GetInt32(), problem.RootElement.GetProperty("free").GetInt32()));
        var order = await GetOrderAsync(staff, quote.Id);
        Assert.Equal((OrderStatus.Quote, quote.Version), (order.Status, order.Version));
        Assert.Empty(Tags(order));
        Assert.DoesNotContain(await BookingsAsync(), b => b.Kind == BookingKind.Order);
        Assert.Single(await EventsAsync(quote.Id));
    }

    [Fact]
    public async Task Confirming_converts_the_callers_holds_into_the_orders_units()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(lines: [(Mini.Id, 2)]));
        var hold = await HoldAsync(staff, 2);

        var withoutHolds = await ConfirmAsync(staff, quote);
        var order = await ConfirmedAsync(staff, quote, [hold.GroupId]);

        await AssertProblem(withoutHolds, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        Assert.Equal(["EXC-0001", "EXC-0002"], Tags(order));
        var bookings = await BookingsAsync();
        Assert.All(bookings.Where(b => b.GroupId == hold.GroupId), b => Assert.Equal(BookingStatus.Released, b.Status));
        Assert.Equal(2, bookings.Count(b => b.Kind == BookingKind.Order && b.Status == BookingStatus.Active));
    }

    [Fact]
    public async Task Converted_holds_keep_their_units_even_when_another_comes_first_by_tag()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());
        var hold = await HoldAsync(staff, 1);
        await Api.CreateAssetAsync(Mini, World.Auckland, "EXC-0000");

        var order = await ConfirmedAsync(staff, quote, [hold.GroupId]);

        Assert.Equal(["EXC-0001"], hold.Assets.Select(a => a.AssetTag));
        Assert.Equal(["EXC-0001"], Tags(order));
    }

    [Fact]
    public async Task Someone_elses_holds_are_not_converted()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(lines: [(Mini.Id, 2)]));
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var theirs = await HoldAsync(manager, 2);

        var response = await ConfirmAsync(staff, quote, [theirs.GroupId]);

        await AssertProblem(response, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        Assert.All((await BookingsAsync()).Where(b => b.GroupId == theirs.GroupId), b => Assert.Equal(BookingStatus.Active, b.Status));
    }

    [Fact]
    public async Task An_expired_quote_is_not_confirmed()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(pickupAt: "2027-03-26T08:00", returnAt: "2027-03-26T17:00"));
        Api.Time.Advance(TimeSpan.FromDays(15));
        using var later = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await ConfirmAsync(later, quote);

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains("The quote expired after 15 Mar 2027. Edit it to price it again.", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quote_whose_pickup_date_has_passed_is_not_confirmed()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());
        Api.Time.Advance(TimeSpan.FromDays(2));
        using var later = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await ConfirmAsync(later, quote);

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains("The pickup date, 2 Mar 2027, has passed.", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quote_can_be_confirmed_on_its_pickup_day_after_the_pickup_time()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());
        Api.Time.Advance(TimeSpan.FromHours(12)); // Tuesday 10:00 in Auckland.
        using var later = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var order = await ConfirmedAsync(later, quote);

        Assert.Equal(OrderStatus.Reserved, order.Status);
        Assert.Contains(OrderAction.CheckOut, order.AllowedActions);
    }

    [Fact]
    public async Task Editing_a_quote_prices_it_again_and_renews_it()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(pickupAt: "2027-03-26T08:00", returnAt: "2027-03-26T17:00"));
        Api.Time.Advance(TimeSpan.FromDays(15));
        using var later = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await SendAsync(
            later, HttpMethod.Put, $"/api/orders/{quote.Id}", EditMini(2, "2027-03-26T08:00", "2027-03-29T17:00", Account.Id), IfMatch(quote));

        var order = await response.ReadOkJsonAsync<OrderResponse>();
        Assert.Equal((OrderStatus.Quote, new DateOnly(2027, 3, 30), Account.Id), (order.Status, order.QuoteValidUntil, order.Customer.Id));
        Assert.Equal((2, 4), (order.Lines.Single().Quantity, order.Lines.Single().ChargeableDays));
        Assert.Equal(Nzd("1260.00"), order.Subtotal);
        Assert.Equal([OrderAction.Edit, OrderAction.Confirm, OrderAction.Cancel], order.AllowedActions);
        Assert.Equal(OrderEventType.Edited, (await EventsAsync(order.Id))[^1].Type);
        Assert.Empty(await BookingsAsync());
    }

    [Fact]
    public async Task Editing_a_reserved_order_reallocates_and_keeps_its_units()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        var before = Assert.Single(await BookingsAsync());

        var order = await (await SendAsync(staff, HttpMethod.Put, $"/api/orders/{reserved.Id}", EditMini(2, returnAt: "2027-03-05T17:00"), IfMatch(reserved)))
            .ReadOkJsonAsync<OrderResponse>();

        Assert.Equal((OrderStatus.Reserved, 4), (order.Status, order.Lines.Single().ChargeableDays));
        Assert.Equal(["EXC-0001", "EXC-0002"], Tags(order));
        var bookings = await BookingsAsync();
        Assert.Equal(BookingStatus.Released, bookings.Single(b => b.Id == before.Id).Status);
        var live = bookings.Where(b => b.Status == BookingStatus.Active).ToList();
        Assert.Equal(2, live.Count);
        Assert.All(live, b => Assert.Equal(order.ReturnAt, b.EndAt));
        var edited = (await EventsAsync(order.Id))[^1];
        Assert.Equal((OrderEventType.Edited, OrderStatus.Reserved, OrderStatus.Reserved), (edited.Type, edited.FromStatus, edited.ToStatus));
    }

    [Fact]
    public async Task An_edit_that_cannot_be_allocated_changes_nothing()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        await HoldAsync(manager, 1);
        var bookingsBefore = await BookingsAsync();

        var response = await SendAsync(staff, HttpMethod.Put, $"/api/orders/{reserved.Id}", EditMini(2, returnAt: "2027-03-05T17:00"), IfMatch(reserved));

        await AssertProblem(response, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        var order = await GetOrderAsync(staff, reserved.Id);
        Assert.Equal((reserved.Version, reserved.ReturnAt, reserved.Total), (order.Version, order.ReturnAt, order.Total));
        Assert.Equal(["EXC-0001"], Tags(order));
        Assert.Equal(
            bookingsBefore.Select(b => (b.Id, b.Status)),
            (await BookingsAsync()).Select(b => (b.Id, b.Status)));
        Assert.Equal(2, (await EventsAsync(order.Id)).Count);
    }

    [Fact]
    public async Task The_edit_forms_counts_take_the_orders_own_units_as_free()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        var quote = await CreateOrderAsync(staff, NewOrder());
        await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        var period = $"from={Tomorrow8}&to=2027-03-05T17:00";

        var everyone = await GetAsync<AvailabilityResponse>(
            staff, $"/api/availability?branchId={World.Auckland.Id}&productId={Mini.Id}&{period}");
        var editing = await GetAsync<AvailabilityResponse>(staff, $"/api/orders/{reserved.Id}/availability?productId={Mini.Id}&{period}");
        var forQuote = await GetAsync<AvailabilityResponse>(staff, $"/api/orders/{quote.Id}/availability?productId={Mini.Id}&{period}");
        var loaders = await GetAsync<AvailabilityResponse>(staff, $"/api/orders/{reserved.Id}/availability?productId={Loader.Id}&{period}");
        var invalid = await staff.GetAsync(
            new Uri($"/api/orders/{reserved.Id}/availability?productId={Mini.Id}&from={Tomorrow8}&to={Tomorrow8}", UriKind.Relative), Ct);

        Assert.Equal((2, 0), (everyone.InService, everyone.Free));
        Assert.Equal((World.Auckland.Id, 2, 1), (editing.BranchId, editing.InService, editing.Free));
        Assert.Equal([AucklandMinis[0].Id], editing.FreeAssetIds);
        Assert.Equal(0, forQuote.Free);
        Assert.Equal([AucklandLoader.Id], loaders.FreeAssetIds);
        await AssertFieldError(invalid, "to");
    }

    [Fact]
    public async Task Editing_can_swap_products_and_rejects_bad_details()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));

        var invalid = await SendAsync(staff, HttpMethod.Put, $"/api/orders/{reserved.Id}", EditMini(1, pickupAt: "2027-03-07T08:00", returnAt: "2027-03-08T17:00"), IfMatch(reserved));
        var swapped = await (await SendAsync(
                staff, HttpMethod.Put, $"/api/orders/{reserved.Id}", Edit(WalkIn.Id, 1, productId: Loader.Id), IfMatch(reserved)))
            .ReadOkJsonAsync<OrderResponse>();

        await AssertFieldError(invalid, "pickupAt");
        Assert.Equal(["LDR-10"], swapped.Lines.Select(l => l.Sku));
        Assert.Equal(["LDR-0001"], Tags(swapped));
        Assert.Equal(1, (await BookingsAsync()).Count(b => b.Status == BookingStatus.Active));
    }

    [Fact]
    public async Task Cancelling_a_reserved_order_releases_its_units()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(lines: [(Mini.Id, 2)])));

        var order = await (await SendAsync(
                staff, HttpMethod.Post, $"/api/orders/{reserved.Id}/cancel", new { reason = " Customer changed plans " }, IfMatch(reserved)))
            .ReadOkJsonAsync<OrderResponse>();

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Empty(order.AllowedActions);
        Assert.All(await BookingsAsync(), b => Assert.Equal(BookingStatus.Released, b.Status));
        var cancelled = (await EventsAsync(order.Id))[^1];
        Assert.Equal((OrderEventType.Cancelled, OrderStatus.Reserved), (cancelled.Type, cancelled.FromStatus));
        Assert.Equal("""{"reason":"Customer changed plans"}""", cancelled.Data);
    }

    [Fact]
    public async Task Cancelling_a_quote_needs_no_reason()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());

        var order = await (await SendAsync(staff, HttpMethod.Post, $"/api/orders/{quote.Id}/cancel", new { }, IfMatch(quote)))
            .ReadOkJsonAsync<OrderResponse>();

        Assert.Equal(OrderStatus.Cancelled, order.Status);
    }

    public static TheoryData<string> Actions() => ["edit", "confirm", "cancel"];

    private async Task<HttpResponseMessage> ActAsync(HttpClient client, string action, OrderResponse order, string? ifMatch, string? key = null) =>
        action switch
        {
            "edit" => await SendAsync(client, HttpMethod.Put, $"/api/orders/{order.Id}", EditMini(2), ifMatch, key),
            "confirm" => await SendAsync(client, HttpMethod.Post, $"/api/orders/{order.Id}/confirm", new { }, ifMatch, key),
            "cancel" => await SendAsync(client, HttpMethod.Post, $"/api/orders/{order.Id}/cancel", new { }, ifMatch, key),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Every_action_needs_the_current_version(string action)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());
        var edited = await (await SendAsync(staff, HttpMethod.Put, $"/api/orders/{quote.Id}", EditMini(1), IfMatch(quote))).ReadOkJsonAsync<OrderResponse>();

        var missing = await ActAsync(staff, action, edited, ifMatch: null);
        var stale = await ActAsync(staff, action, edited, IfMatch(quote));

        await AssertProblem(missing, HttpStatusCode.PreconditionRequired, "VERSION_REQUIRED");
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        Assert.Equal(edited.Version, (await GetOrderAsync(staff, quote.Id)).Version);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task A_cancelled_order_allows_none_of_them(string action)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());
        var cancelled = await (await SendAsync(staff, HttpMethod.Post, $"/api/orders/{quote.Id}/cancel", new { }, IfMatch(quote)))
            .ReadOkJsonAsync<OrderResponse>();

        var response = await ActAsync(staff, action, cancelled, IfMatch(cancelled));

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Contains("A cancelled order cannot be", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reserved_order_is_not_confirmed_again()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));

        var response = await ConfirmAsync(staff, reserved);

        await AssertProblem(response, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Sending_an_action_again_with_its_key_repeats_the_answer(string action)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());

        var first = await ActAsync(staff, action, quote, IfMatch(quote), key: $"{action}-1");
        var repeat = await ActAsync(staff, action, quote, IfMatch(quote), key: $"{action}-1");

        var once = await first.ReadOkJsonAsync<OrderResponse>();
        var again = await repeat.ReadOkJsonAsync<OrderResponse>();
        Assert.Equal((once.Status, once.Version, once.Total), (again.Status, again.Version, again.Total));
        Assert.Equal(["true"], repeat.Headers.GetValues(IdempotencyKeys.ReplayedHeaderName));
        Assert.Equal(2, (await EventsAsync(quote.Id)).Count);
        Assert.True((await BookingsAsync()).Count(b => b.Kind == BookingKind.Order) <= 1);
    }

    [Fact]
    public async Task Actions_on_an_unknown_order_are_not_found()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var response = await SendAsync(admin, HttpMethod.Post, "/api/orders/999999/cancel", new { }, "\"AAAAAAAAB9E=\"");

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }
}

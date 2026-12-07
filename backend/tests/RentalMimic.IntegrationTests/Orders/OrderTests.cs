using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>Creating, reading and listing orders (M5-3).</summary>
public sealed partial class OrderTests(ApiFactory api) : OrderTestBase(api)
{
    [Fact]
    public async Task Staff_save_a_quote_priced_from_the_regions_list_that_holds_no_units()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(notes: "  Site gate code 1234  "));

        var order = await response.ReadOkJsonAsync<OrderResponse>(HttpStatusCode.Created);
        Assert.Matches(NumberPattern(), order.Number);
        Assert.Equal($"/api/orders/{order.Id}", response.Headers.Location?.ToString());
        Assert.Equal(IfMatch(order), response.Headers.ETag?.ToString());
        Assert.Equal(OrderStatus.Quote, order.Status);
        Assert.Equal(new OrderBranch(World.Auckland.Id, "AKL01", "Auckland", "Pacific/Auckland"), order.Branch);
        Assert.Equal(new OrderCustomer(WalkIn.Id, WalkIn.Code, "Ana Lee", CustomerType.WalkIn), order.Customer);
        Assert.Equal(DateTimeOffset.Parse("2027-03-02T08:00+13:00", null), order.PickupAt);
        Assert.Equal(TimeSpan.FromHours(13), order.PickupAt.Offset);
        Assert.Equal(DateTimeOffset.Parse("2027-03-04T17:00+13:00", null), order.ReturnAt);
        Assert.Equal((new DateOnly(2027, 3, 15), new OrderPriceList(NorthList.Id, "North 2027", new DateOnly(2027, 1, 1), null)), (order.QuoteValidUntil, order.PriceList));
        Assert.Equal((Currency.NZD, 0m, 0.15m), (order.Currency, order.DiscountPercent, order.TaxRate));
        var line = Assert.Single(order.Lines);
        Assert.Equal(("EXC-17", 1, false, 3), (line.Sku, line.Quantity, line.IsHalfDay, line.ChargeableDays));
        Assert.Equal([new QuoteUnit(ChargeUnit.Day, 3, Nzd("180.00"), Nzd("540.00"))], line.Units);
        Assert.Equal(Nzd("180.00"), line.Rates.DayRate);
        Assert.Empty(line.Assets);
        Assert.Equal((Nzd("540.00"), Nzd("81.00"), Nzd("621.00")), (order.Subtotal, order.Tax, order.Total));
        Assert.Equal("Site gate code 1234", order.Notes);
        Assert.Equal([OrderAction.Edit, OrderAction.Confirm, OrderAction.Cancel], order.AllowedActions);
        Assert.Empty(await BookingsAsync());
        var stored = await Api.QueryAsync(db => db.Set<Order>().SingleAsync(o => o.Id == order.Id, Ct));
        Assert.Equal((new DateOnly(2027, 3, 2), new DateOnly(2027, 3, 4), World.AucklandStaff.Id), (stored.PickupDate, stored.ReturnDate, stored.CreatedBy));
    }

    [Fact]
    public async Task A_quote_costs_what_the_quote_api_says()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var body = NewOrder(customerId: Account.Id, lines: [(Mini.Id, 2), (Loader.Id, 1)]);

        var order = await CreateOrderAsync(client, body);
        var quote = await (await client.SendJsonAsync(HttpMethod.Post, "/api/pricing/quote", body)).ReadOkJsonAsync<QuoteResponse>();

        Assert.Equal(
            (quote.Gross, quote.Discount, quote.Subtotal, quote.Tax, quote.Total),
            (order.Gross, order.Discount, order.Subtotal, order.Tax, order.Total));
        Assert.Equal(
            quote.Lines.Select(l => (l.Sku, l.Quantity, l.ChargeableDays, l.Units.Count, l.Gross, l.Discount, l.Net)),
            order.Lines.Select(l => (l.Sku, l.Quantity, l.ChargeableDays, l.Units.Count, l.Gross, l.Discount, l.Net)));
        Assert.Equal(12.5m, order.DiscountPercent);
        Assert.Equal(Nzd("1539.56"), order.Total);
    }

    public static TheoryData<string, string> Invalid() => new()
    {
        { "customerId", """{"branchId":0,"customerId":0,"pickupAt":"2027-03-02T08:00","returnAt":"2027-03-04T17:00","lines":[{"productId":1,"quantity":1}]}""" },
        { "lines", """{"branchId":1,"customerId":1,"pickupAt":"2027-03-02T08:00","returnAt":"2027-03-04T17:00","lines":[]}""" },
        { "lines[1].productId", """{"branchId":1,"customerId":1,"pickupAt":"2027-03-02T08:00","returnAt":"2027-03-04T17:00","lines":[{"productId":7,"quantity":1},{"productId":7,"quantity":2}]}""" },
        { "lines[0].quantity", """{"branchId":1,"customerId":1,"pickupAt":"2027-03-02T08:00","returnAt":"2027-03-04T17:00","lines":[{"productId":7,"quantity":21}]}""" },
        { "returnAt", """{"branchId":1,"customerId":1,"pickupAt":"2027-03-02T08:00","returnAt":"2027-03-02T08:00","lines":[{"productId":7,"quantity":1}]}""" },
        { "pickupAt", """{"branchId":1,"customerId":1,"pickupAt":"2027-03-02T08:00:30","returnAt":"2027-03-04T17:00","lines":[{"productId":7,"quantity":1}]}""" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Field_rules_are_checked_before_anything_else(string field, string json)
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync(new Uri("/api/orders", UriKind.Relative), content, Ct);

        await AssertFieldError(response, field);
        Assert.Equal(0, await OrderCountAsync());
    }

    [Fact]
    public async Task Notes_are_at_most_500_characters()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(notes: new string('x', 501)));

        await AssertFieldError(response, "notes");
    }

    [Theory]
    [InlineData("2027-03-01T08:00", "2027-03-04T17:00", "pickupAt", "Choose a pickup that is not in the past.")]
    [InlineData("2027-03-07T08:00", "2027-03-08T17:00", "pickupAt", "The branch is closed on Sun 7 Mar 2027.")]
    [InlineData("2027-03-02T08:00", "2027-03-02T18:00", "returnAt", "The branch is open from 07:00 to 17:00 on Tue 2 Mar 2027.")]
    public async Task The_period_starts_now_or_later_and_in_opening_hours(string pickupAt, string returnAt, string field, string message)
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(pickupAt: pickupAt, returnAt: returnAt));

        await AssertFieldError(response, field);
        Assert.Contains(message, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_customer_and_products_must_exist_and_be_active()
    {
        var inactive = await Api.CreateWalkInAsync("Old Customer", isActive: false);
        var retired = await Api.CreateProductAsync(await Api.CreateCategoryAsync("Pumps"), "PMP-01", "Old pump", isActive: false);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await SendAsync(
            client, HttpMethod.Post, "/api/orders", NewOrder(customerId: inactive.Id, lines: [(Mini.Id, 1), (retired.Id, 1), (999_999, 1)]));

        await AssertFieldError(response, "customerId");
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("This customer is inactive.", body, StringComparison.Ordinal);
        Assert.Contains("\"lines[1].productId\":[\"This product is no longer offered.\"]", body, StringComparison.Ordinal);
        Assert.Contains("\"lines[2].productId\":[\"Choose a product.\"]", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_branch_is_a_field_error()
    {
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(branchId: 999_999));

        await AssertFieldError(response, "branchId");
    }

    [Fact]
    public async Task Without_a_price_list_there_is_no_order()
    {
        var south = await Api.CreateRegionAsync("STH", "South");
        var christchurch = await Api.CreateBranchAsync(south, "CHC01", "Christchurch");
        await Api.OpenAsync(christchurch);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(branchId: christchurch.Id));

        await AssertProblem(response, HttpStatusCode.UnprocessableEntity, "NO_PRICE");
        Assert.Contains("No price list applies to South on 2 Mar 2027.", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, await OrderCountAsync());
    }

    [Fact]
    public async Task Sending_a_create_again_with_its_key_returns_the_same_quote()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var first = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(), key: "order-1");
        var repeat = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(), key: "order-1");
        var other = await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder(lines: [(Mini.Id, 2)]), key: "order-1");

        var created = await first.ReadOkJsonAsync<OrderResponse>(HttpStatusCode.Created);
        var replayed = await repeat.ReadOkJsonAsync<OrderResponse>(HttpStatusCode.Created);
        Assert.Equal(created.Id, replayed.Id);
        Assert.Equal(["true"], repeat.Headers.GetValues(IdempotencyKeys.ReplayedHeaderName));
        await AssertProblem(other, HttpStatusCode.UnprocessableEntity, "IDEMPOTENCY_KEY_REUSED");
        Assert.Equal(1, await OrderCountAsync());
    }

    [Fact]
    public async Task An_order_is_read_with_its_version()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var created = await CreateOrderAsync(client, NewOrder(customerId: Account.Id, lines: [(Mini.Id, 2), (Loader.Id, 1)]));

        var response = await client.GetAsync(new Uri($"/api/orders/{created.Id}", UriKind.Relative), Ct);

        var order = await response.ReadOkJsonAsync<OrderResponse>();
        Assert.Equal(IfMatch(created), response.Headers.ETag?.ToString());
        Assert.Equal(
            (created.Number, created.Status, created.Customer, created.PickupAt, created.Total, created.Version),
            (order.Number, order.Status, order.Customer, order.PickupAt, order.Total, order.Version));
        Assert.Equal(["EXC-17", "LDR-10"], order.Lines.Select(l => l.Sku));
        Assert.Equal(created.Lines.SelectMany(l => l.Units), order.Lines.SelectMany(l => l.Units));
        Assert.Equal(created.AllowedActions, order.AllowedActions);
    }

    [Fact]
    public async Task An_unknown_order_is_not_found()
    {
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.GetAsync(new Uri("/api/orders/999999", UriKind.Relative), Ct);

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Allowed_actions_follow_the_dates_at_the_branch()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var created = await CreateOrderAsync(client, NewOrder(pickupAt: "2027-03-26T08:00", returnAt: "2027-03-26T17:00"));

        // The session lasts 10 hours, so each day starts with a new sign-in.
        Api.Time.Advance(TimeSpan.FromDays(14));
        using var onTheLastDay = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var lastDay = await GetOrderAsync(onTheLastDay, created.Id);
        Api.Time.Advance(TimeSpan.FromDays(1));
        using var theDayAfter = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var expired = await GetOrderAsync(theDayAfter, created.Id);

        Assert.Equal([OrderAction.Edit, OrderAction.Confirm, OrderAction.Cancel], lastDay.AllowedActions);
        Assert.Equal([OrderAction.Edit, OrderAction.Cancel], expired.AllowedActions);
    }

    [Fact]
    public async Task Events_say_what_happened_and_who_did_it()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var order = await CreateOrderAsync(client, NewOrder());

        var events = await (await client.GetAsync(new Uri($"/api/orders/{order.Id}/events", UriKind.Relative), Ct))
            .ReadOkJsonAsync<List<OrderEventResponse>>();

        var created = Assert.Single(events);
        Assert.Equal((OrderEventType.Created, null, OrderStatus.Quote), (created.Type, created.FromStatus, created.ToStatus));
        Assert.Equal((World.AucklandStaff.Id, World.AucklandStaff.DisplayName), (created.By, created.ByName));
        Assert.Equal(DateTimeOffset.Parse("2027-03-01T22:00+13:00", null), created.At);
        Assert.Equal(new OrderEventData(Total: Nzd("621.00")), created.Data);
    }

    [Fact]
    public async Task The_list_filters_by_branch_status_customer_dates_and_text()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var tuesday = await CreateOrderAsync(admin, NewOrder());
        var wednesday = await CreateOrderAsync(admin, NewOrder(customerId: Account.Id, pickupAt: "2027-03-03T08:00"));
        var hamilton = await CreateOrderAsync(admin, NewOrder(branchId: World.Hamilton.Id, pickupAt: "2027-03-05T08:00", returnAt: "2027-03-05T17:00"));

        async Task<int[]> Ids(string query) =>
            [.. (await (await admin.GetAsync(new Uri($"/api/orders{query}", UriKind.Relative), Ct))
                .ReadOkJsonAsync<PagedResult<OrderSummary>>()).Items.Select(o => o.Id)];

        Assert.Equal([hamilton.Id, wednesday.Id, tuesday.Id], await Ids(""));
        Assert.Equal([wednesday.Id, tuesday.Id], await Ids($"?branchId={World.Auckland.Id}"));
        Assert.Equal([wednesday.Id], await Ids($"?customerId={Account.Id}"));
        Assert.Equal([hamilton.Id, wednesday.Id, tuesday.Id], await Ids("?status=Quote"));
        Assert.Empty(await Ids("?status=Reserved"));
        Assert.Equal([wednesday.Id], await Ids("?from=2027-03-03&to=2027-03-04"));
        Assert.Equal([hamilton.Id], await Ids("?from=2027-03-05"));
        Assert.Equal([wednesday.Id], await Ids("?q=harbour"));
        Assert.Equal([tuesday.Id], await Ids($"?q={tuesday.Number[^6..]}"));
        Assert.Equal([wednesday.Id], await Ids("?page=2&pageSize=1"));

        var summary = (await (await admin.GetAsync(new Uri("/api/orders?q=harbour", UriKind.Relative), Ct))
            .ReadOkJsonAsync<PagedResult<OrderSummary>>()).Items.Single();
        Assert.Equal(
            new OrderSummary(
                wednesday.Id, wednesday.Number, OrderStatus.Quote, OrderSource.BackOffice, World.Auckland.Id, "AKL01", Account.Id, Account.Code, "Harbour Builders",
                wednesday.PickupAt, wednesday.ReturnAt, new DateOnly(2027, 3, 15), wednesday.Total),
            summary);
    }

    [Fact]
    public async Task The_text_search_finds_orders_whatever_the_number_of_matching_customers()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var many = Enumerable.Range(1, OrderEndpoints.MaxSearchCustomers + 1)
            .Select(i => new Customer { Name = $"Kauri Contractors {i:D4}", Type = CustomerType.WalkIn, Phone = "021 555 0100" })
            .ToArray();
        await Api.SaveAsync(many);
        var first = await CreateOrderAsync(admin, NewOrder(customerId: many[0].Id));
        var last = await CreateOrderAsync(admin, NewOrder(customerId: many[^1].Id, pickupAt: "2027-03-03T08:00"));

        async Task<PagedResult<OrderSummary>> SearchAsync(string term) =>
            await (await admin.GetAsync(new Uri($"/api/orders?q={Uri.EscapeDataString(term)}", UriKind.Relative), Ct))
                .ReadOkJsonAsync<PagedResult<OrderSummary>>();

        // More customers match than go in a list, then just one, then none.
        var all = await SearchAsync("Kauri");
        var one = await SearchAsync($"Contractors {OrderEndpoints.MaxSearchCustomers + 1:D4}");
        var none = await SearchAsync("Totara");

        Assert.Equal([last.Id, first.Id], all.Items.Select(o => o.Id));
        Assert.Equal(2, all.Total);
        Assert.Equal([last.Id], one.Items.Select(o => o.Id));
        Assert.Equal(0, none.Total);
    }

    [Fact]
    public async Task A_date_range_must_not_end_before_it_starts()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.GetAsync(new Uri("/api/orders?from=2027-03-05&to=2027-03-04", UriKind.Relative), Ct);

        await AssertFieldError(response, "to");
    }

    [GeneratedRegex(@"^AKL01-\d{6}$")]
    private static partial Regex NumberPattern();
}

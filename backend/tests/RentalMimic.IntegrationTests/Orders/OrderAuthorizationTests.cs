using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>
/// Every role against every order endpoint, for an order at Auckland. Staff work with their home
/// branch's orders, region managers with their region's, admins with all. An order outside the
/// user's scope is 404, so its existence does not leak; creating one at another branch is 403,
/// since branches are visible to everyone.
/// </summary>
public sealed class OrderAuthorizationTests(ApiFactory api) : OrderTestBase(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Rows =
    [
        //                                 Admin OwnMgr OtherMgr Staff Anon
        ("GET /orders",                     [200, 200, 200, 200, 401]),
        ("POST /orders",                    [201, 201, 403, 201, 401]),
        ("GET /orders/akl",                 [200, 200, 404, 200, 401]),
        ("GET /orders/akl/events",          [200, 200, 404, 200, 401]),
        ("GET /orders/akl/availability",    [200, 200, 404, 200, 401]),
        ("PUT /orders/akl",                 [200, 200, 404, 200, 401]),
        ("POST /orders/akl/confirm",        [200, 200, 404, 200, 401]),
        ("POST /orders/akl/cancel",         [200, 200, 404, 200, 401]),
        ("POST /orders/akl/check-out",      [200, 200, 404, 200, 401]),
        ("POST /orders/akl/check-in",       [200, 200, 404, 200, 401]),
        ("POST /orders/akl/close",          [200, 200, 404, 200, 401]),
        ("GET /branches/akl/board",         [200, 200, 403, 200, 401]),
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        OrderResponse order;
        using (var admin = await SignedInClientAsync(TestData.AdminEmail))
        {
            order = await CreateOrderAsync(admin, NewOrder());
            if (endpoint is "POST /orders/akl/check-out" or "POST /orders/akl/check-in" or "POST /orders/akl/close")
            {
                order = await ConfirmedAsync(admin, order);
            }
        }

        // An order to check out, check in or close is moved on to Tuesday 08:00, its pickup, or later.
        if (endpoint is "POST /orders/akl/check-in" or "POST /orders/akl/close")
        {
            using var admin = await LaterAsync(TimeSpan.FromHours(10), TestData.AdminEmail);
            order = await CheckedOutAsync(admin, order);
        }

        if (endpoint is "POST /orders/akl/close")
        {
            using var admin = await LaterAsync(TimeSpan.FromHours(1), TestData.AdminEmail);
            order = await CheckedInAsync(admin, order);

            // An order closes with nothing owed (M16): the customer pays what the hire cost.
            order = await PaidInFullAsync(admin, order);
        }

        // A check-out waits for the pickup date, and a check-in comes after the check-out.
        Api.Time.Advance(endpoint switch
        {
            "POST /orders/akl/check-out" => TimeSpan.FromHours(10),
            "POST /orders/akl/check-in" => TimeSpan.FromHours(1),
            _ => TimeSpan.Zero,
        });

        var orderId = order.Id;

        using var client = await ClientForAsync(actor);

        var response = endpoint switch
        {
            "GET /orders" => await SendAsync(client, HttpMethod.Get, "/api/orders"),
            "POST /orders" => await SendAsync(client, HttpMethod.Post, "/api/orders", NewOrder()),
            "GET /orders/akl" => await SendAsync(client, HttpMethod.Get, $"/api/orders/{orderId}"),
            "GET /orders/akl/events" => await SendAsync(client, HttpMethod.Get, $"/api/orders/{orderId}/events"),
            "GET /orders/akl/availability" => await SendAsync(
                client, HttpMethod.Get, $"/api/orders/{orderId}/availability?productId={Mini.Id}&from={Tomorrow8}&to={Thursday17}"),
            "PUT /orders/akl" => await SendAsync(client, HttpMethod.Put, $"/api/orders/{orderId}", EditMini(2), IfMatch(order)),
            "POST /orders/akl/confirm" => await SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/confirm", new { }, IfMatch(order)),
            "POST /orders/akl/cancel" => await SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/cancel", new { }, IfMatch(order)),
            "POST /orders/akl/check-out" => await SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/check-out", AsAllocated(order), IfMatch(order)),
            "POST /orders/akl/check-in" => await SendAsync(
                client, HttpMethod.Post, $"/api/orders/{orderId}/check-in", AllGood(order), IfMatch(order)),
            "POST /orders/akl/close" => await SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/close", null, IfMatch(order)),
            "GET /branches/akl/board" => await SendAsync(client, HttpMethod.Get, $"/api/branches/{World.Auckland.Id}/board"),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }

    [Fact]
    public async Task Staff_cannot_create_or_see_orders_at_another_branch()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var hamilton = await CreateOrderAsync(admin, NewOrder(branchId: World.Hamilton.Id));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var create = await SendAsync(staff, HttpMethod.Post, "/api/orders", NewOrder(branchId: World.Hamilton.Id));
        var read = await SendAsync(staff, HttpMethod.Get, $"/api/orders/{hamilton.Id}");

        await MatrixAssert.StatusAsync(create, 403);
        await MatrixAssert.StatusAsync(read, 404);
    }

    [Theory]
    [InlineData(TestData.AdminEmail, new[] { "AKL01", "HAM01", "SYD01" })]
    [InlineData(TestData.NorthManagerEmail, new[] { "AKL01", "HAM01" })]
    [InlineData(TestData.AustraliaManagerEmail, new[] { "SYD01" })]
    [InlineData(TestData.AucklandStaffEmail, new[] { "AKL01" })]
    public async Task Lists_hold_only_the_orders_in_the_users_scope(string email, string[] branches)
    {
        using (var admin = await SignedInClientAsync(TestData.AdminEmail))
        {
            await CreateOrderAsync(admin, NewOrder());
            await CreateOrderAsync(admin, NewOrder(branchId: World.Hamilton.Id));
            await CreateOrderAsync(admin, NewOrder(branchId: World.Sydney.Id));
        }

        using var client = await SignedInClientAsync(email);

        var all = await (await SendAsync(client, HttpMethod.Get, "/api/orders")).ReadOkJsonAsync<PagedResult<OrderSummary>>();
        var asked = await (await SendAsync(client, HttpMethod.Get, $"/api/orders?branchId={World.Sydney.Id}"))
            .ReadOkJsonAsync<PagedResult<OrderSummary>>();

        Assert.Equal(branches, all.Items.Select(o => o.BranchCode).Order());
        Assert.Equal(branches.Length, all.Total);
        Assert.Equal(branches.Contains("SYD01") ? 1 : 0, asked.Total);
    }
}

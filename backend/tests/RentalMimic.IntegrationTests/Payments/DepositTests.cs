using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Payments;

/// <summary>
/// The design's M14 deposit: an online order takes 20% of its total, at least 50, within 30
/// minutes, on the provider's checkout page, here the fake's; staff orders take none.
/// </summary>
public sealed class DepositTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Buyer = "buyer@harbour.example";
    private const string Thursday8 = "2027-03-04T08:00";
    private const string Friday17 = "2027-03-05T17:00";
    private static readonly TimeSpan Auckland = TimeSpan.FromHours(13);

    private FakeGateway Fake => Api.Services.GetRequiredService<FakeGateway>();

    [Fact]
    public async Task Placing_an_online_order_takes_a_deposit_to_pay_on_the_providers_page_within_30_minutes()
    {
        using var client = await BuyerAsync();

        var order = await PlaceAsync(client);

        var total = Amount(order.Total);
        var deposit = Assert.IsType<DepositResponse>(order.Deposit);
        Assert.Equal(DepositRule.For(total), Amount(deposit.Amount));
        Assert.Equal(
            (PaymentStatus.Pending, new DateTimeOffset(2027, 3, 1, 22, 30, 0, Auckland), (DateTimeOffset?)null),
            (deposit.Status, deposit.PayBy, deposit.PaidAt));
        Assert.Equal(Nzd((total - Amount(deposit.Amount)).ToString("0.00", CultureInfo.InvariantCulture)), deposit.PayAtBranch);
        var stored = await Api.QueryAsync(db => db.Payments().SingleAsync(Ct));
        var login = await LoginIdAsync();
        Assert.Equal((PaymentProvider.Fake, login, deposit.CheckoutUrl), (stored.Provider, stored.CreatedBy, stored.CheckoutUrl));
        Assert.Equal($"http://localhost:5190/fake-checkout/{stored.SessionId}", deposit.CheckoutUrl);
        Assert.StartsWith("cs_fake_", stored.SessionId, StringComparison.Ordinal);

        var read = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}");
        var listed = Assert.Single(await GetAsync<List<ShopOrderSummary>>(client, "/api/shop/orders"));
        Assert.Equal(deposit, read.Deposit);
        Assert.Equal(deposit, listed.Deposit);
    }

    [Fact]
    public async Task The_confirmation_asks_for_the_deposit_by_its_time_and_says_what_is_left_for_the_branch()
    {
        using var client = await BuyerAsync();

        var order = await PlaceAsync(client);

        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.OrderConfirmed);
        var deposit = order.Deposit!;
        Assert.Contains(
            $"To keep it, pay the deposit of {deposit.Amount.Amount} NZD by Mon 1 Mar 2027, 10:30 PM; if it is not paid by then, the booking is cancelled.",
            email.TextBody,
            StringComparison.Ordinal);
        Assert.Contains($"Left to pay at the branch: {deposit.PayAtBranch.Amount} NZD.", email.TextBody, StringComparison.Ordinal);
        Assert.EndsWith($"/account/orders/{order.Number}", EmailTestData.LinkIn(email).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_that_cannot_be_reached_leaves_the_order_placed_and_its_deposit_payable_from_its_page()
    {
        using var client = await BuyerAsync();
        Fake.FailToCreate = true;

        var order = await PlaceAsync(client);
        var unavailable = await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/deposit");
        Fake.FailToCreate = false;
        var paying = await (await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/deposit")).ReadOkJsonAsync<DepositResponse>();
        var again = await (await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/deposit")).ReadOkJsonAsync<DepositResponse>();

        Assert.Equal((OrderStatus.Reserved, PaymentStatus.Pending, null), (order.Status, order.Deposit!.Status, order.Deposit.CheckoutUrl));
        await AssertProblem(unavailable, HttpStatusCode.ServiceUnavailable, "PAYMENT_UNAVAILABLE");
        Assert.StartsWith("http://localhost:5190/fake-checkout/cs_fake_", paying.CheckoutUrl, StringComparison.Ordinal);
        Assert.Equal(paying.CheckoutUrl, again.CheckoutUrl);
        Assert.EndsWith(await Api.QueryAsync(db => db.Payments().Select(p => p.SessionId!).SingleAsync(Ct)), paying.CheckoutUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_its_time_a_deposit_has_no_checkout_page_and_cannot_be_paid()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);

        Api.Time.Advance(DepositRule.PayWithin);
        var read = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}");
        var late = await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/deposit");

        Assert.Equal((PaymentStatus.Pending, null), (read.Deposit!.Status, read.Deposit.CheckoutUrl));
        await AssertProblem(late, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Fact]
    public async Task Staff_orders_take_no_deposit_and_another_customers_order_is_not_found()
    {
        using var client = await BuyerAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffMade = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(customerId: Account.Id, pickupAt: Thursday8, returnAt: Friday17)));
        using var other = await BuyerAsync("other@builders.example", (await Api.CreateAccountAsync("Other Builders", "other@builders.example")).Id);
        var theirs = await PlaceAsync(other);

        var read = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{staffMade.Number}");
        var noDeposit = await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{staffMade.Number}/deposit");
        var notMine = await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{theirs.Number}/deposit");

        Assert.Null(read.Deposit);
        await AssertProblem(noDeposit, HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(notMine, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal(1, await Api.QueryAsync(db => db.Payments().CountAsync(Ct)));
    }

    [Fact]
    public async Task The_fake_checkout_shows_a_session_to_its_customer_only_and_takes_one_payment()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        var session = await Api.QueryAsync(db => db.Payments().Select(p => p.SessionId!).SingleAsync(Ct));
        using var other = await BuyerAsync("other@builders.example", (await Api.CreateAccountAsync("Other Builders", "other@builders.example")).Id);

        var shown = await GetAsync<FakeCheckoutResponse>(client, $"/api/shop/fake-checkout/{session}");
        var theirs = await other.GetAsync(new Uri($"/api/shop/fake-checkout/{session}", UriKind.Relative), Ct);
        var unknown = await client.GetAsync(new Uri("/api/shop/fake-checkout/cs_fake_unknown", UriKind.Relative), Ct);
        var notTheirs = await SendAsync(other, HttpMethod.Post, $"/api/shop/fake-checkout/{session}/pay");
        var paid = await (await SendAsync(client, HttpMethod.Post, $"/api/shop/fake-checkout/{session}/pay")).ReadOkJsonAsync<FakeCheckoutResponse>();
        var twice = await SendAsync(client, HttpMethod.Post, $"/api/shop/fake-checkout/{session}/pay");

        Assert.Equal(
            ($"Deposit for Mimic Hire booking {order.Number}", order.Deposit!.Amount, CheckoutState.Open),
            (shown.Description, shown.Amount, shown.State));
        Assert.Equal(
            ($"http://localhost:5190/account/orders/{order.Number}?paid=1", $"http://localhost:5190/account/orders/{order.Number}"),
            (shown.SuccessUrl, shown.CancelUrl));
        await AssertProblem(theirs, HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(unknown, HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(notTheirs, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal(CheckoutState.Complete, paid.State);
        await AssertProblem(twice, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.True(shown.ExpiresAt >= order.Deposit.PayBy);
    }

    private async Task<HttpClient> BuyerAsync(string email = Buyer, int? customerId = null)
    {
        await Api.CreateCustomerLoginAsync(email, customerId ?? Account.Id);
        return await Api.SignedInShopClientAsync(email);
    }

    private Task<int?> LoginIdAsync() =>
        Api.QueryAsync(db => db.Users.Where(u => u.Email == Buyer).Select(u => (int?)u.Id).SingleAsync(Ct));

    /// <summary>Adds a mini to an empty cart and places it.</summary>
    private async Task<ShopOrderResponse> PlaceAsync(HttpClient client)
    {
        var cart = await (await SendAsync(
                client,
                HttpMethod.Post,
                "/api/shop/cart/lines",
                new { product = Mini.Slug, quantity = 1, branch = "auckland", pickupAt = Thursday8, returnAt = Friday17 }))
            .ReadOkJsonAsync<CartResponse>();
        return await (await SendAsync(
                client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = cart.Price!.Total.Amount }, $"\"{cart.Version}\""))
            .ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);
    }

    private static decimal Amount(RentalMimic.Api.Modules.Pricing.Money money) => decimal.Parse(money.Amount, CultureInfo.InvariantCulture);
}

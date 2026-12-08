using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Payments;

/// <summary>
/// The design's M14 deposit job: an order whose deposit is unpaid at its time is cancelled as its
/// customer, unless the provider says it was paid at the last moment; a paid deposit of a
/// cancelled order is refunded, and a refund that fails is tried again from 1 minute, doubling to
/// 1 hour, 10 times, then shows to staff.
/// </summary>
public sealed class DepositJobTests(ApiFactory api) : PaymentTestBase(api)
{
    private DepositJob Job => Api.Services.GetRequiredService<DepositJob>();

    [Fact]
    public async Task An_unpaid_deposit_at_its_time_cancels_its_order_as_the_customer_releases_its_units_and_emails_them()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        var session = (await PaymentAsync()).SessionId!;
        Api.Time.Advance(DepositRule.PayWithin);

        var run = await Job.RunAsync(Ct);

        Assert.Equal(new DepositJobRun(1, 0, 0, 0, 0), run);
        var read = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}");
        Assert.Equal((OrderStatus.Cancelled, PaymentStatus.Expired, (string?)null), (read.Status, read.Deposit!.Status, read.Deposit.CheckoutUrl));
        Assert.Equal(CheckoutState.Expired, Fake.Find(session)!.Session.State);
        var cancelled = Assert.Single(await EventsAsync(order.Number), e => e.Type == OrderEventType.Cancelled);
        Assert.Equal((await LoginIdAsync(), Api.Time.GetUtcNow()), ((int?)cancelled.By, cancelled.At));
        Assert.Contains(DepositRule.NotPaidInTime, cancelled.Data, StringComparison.Ordinal);
        Assert.Equal(
            [BookingStatus.Released],
            (await BookingsOfAsync(order.Number)).Select(b => b.Status).Distinct());

        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.OrderCancelled);
        Assert.Contains("is cancelled, because its deposit was not paid in time. Nothing is owed for it.", email.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("refunded", email.TextBody, StringComparison.Ordinal);

        Assert.Equal(new DepositJobRun(0, 0, 0, 0, 0), await Job.RunAsync(Ct));
    }

    [Fact]
    public async Task Before_its_time_an_unpaid_deposit_is_left_alone()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        Api.Time.Advance(DepositRule.PayWithin - TimeSpan.FromSeconds(1));

        Assert.Equal(new DepositJobRun(0, 0, 0, 0, 0), await Job.RunAsync(Ct));

        var read = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}");
        Assert.Equal((OrderStatus.Reserved, PaymentStatus.Pending), (read.Status, read.Deposit!.Status));
    }

    [Fact]
    public async Task A_session_paid_at_the_last_moment_is_recorded_paid_instead()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        // Paid at the provider, with its event still on the way.
        var paid = Fake.Pay((await PaymentAsync()).SessionId!)!;
        Api.Time.Advance(DepositRule.PayWithin);

        Assert.Equal(new DepositJobRun(0, 1, 0, 0, 0), await Job.RunAsync(Ct));

        var payment = await PaymentAsync();
        Assert.Equal((PaymentStatus.Paid, paid.Session.PaymentIntentId), (payment.Status, payment.PaymentIntentId));
        Assert.Equal(OrderStatus.Reserved, (await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}")).Status);
        var deposited = Assert.Single(await EventsAsync(order.Number), e => e.Type == OrderEventType.DepositPaid);
        Assert.Contains("found paid when its time to pay ran out", deposited.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_that_cannot_close_the_session_leaves_the_order_for_the_next_run()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        Api.Time.Advance(DepositRule.PayWithin);
        Fake.FailToExpire = true;

        var unreachable = await Job.RunAsync(Ct);
        var reserved = (await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}")).Status;
        Fake.FailToExpire = false;
        var reached = await Job.RunAsync(Ct);

        Assert.Equal(new DepositJobRun(0, 0, 0, 0, 0), unreachable);
        Assert.Equal(OrderStatus.Reserved, reserved);
        Assert.Equal(new DepositJobRun(1, 0, 0, 0, 0), reached);
    }

    [Fact]
    public async Task An_order_staff_cancelled_first_only_has_its_unpaid_deposit_expired()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffView = await GetOrderAsync(staff, await OrderIdAsync(order.Number));
        await (await SendAsync(staff, HttpMethod.Post, $"/api/orders/{staffView.Id}/cancel", new { reason = "Customer rang" }, IfMatch(staffView)))
            .ReadOkJsonAsync<OrderResponse>();
        Api.Time.Advance(DepositRule.PayWithin);

        Assert.Equal(new DepositJobRun(0, 0, 0, 0, 0), await Job.RunAsync(Ct));

        Assert.Equal(PaymentStatus.Expired, (await PaymentAsync()).Status);
        Assert.Single(await EventsAsync(order.Number), e => e.Type == OrderEventType.Cancelled);
        Assert.DoesNotContain(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.OrderCancelled);
    }

    [Fact]
    public async Task Cancelling_a_paid_order_online_refunds_its_deposit_and_the_email_says_so()
    {
        using var client = await BuyerAsync();
        var order = await PaidAsync(client);

        var cancelled = await (await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/cancel", ifMatch: $"\"{order.Version}\""))
            .ReadOkJsonAsync<ShopOrderResponse>();
        Api.Time.Advance(TimeSpan.FromSeconds(30));
        var run = await Job.RunAsync(Ct);

        Assert.Equal(PaymentStatus.Paid, cancelled.Deposit!.Status);
        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.OrderCancelled);
        Assert.Contains(
            $"The deposit you paid, {order.Deposit!.Amount.Amount} NZD, is refunded to the card you paid with. Your bank can take up to 10 days to show it.",
            email.TextBody,
            StringComparison.Ordinal);
        Assert.Equal(new DepositJobRun(0, 0, 1, 1, 0), run);
        var payment = await PaymentAsync();
        Assert.Equal((PaymentStatus.Refunded, (DateTimeOffset?)Api.Time.GetUtcNow(), 0), (payment.Status, payment.RefundedAt, payment.RefundAttempts));
        var refunded = Assert.Single(await EventsAsync(order.Number), e => e.Type == OrderEventType.DepositRefunded);
        Assert.Equal(await LoginIdAsync(), (int?)refunded.By);
        Assert.Equal(PaymentStatus.Refunded, (await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}")).Deposit!.Status);
    }

    [Fact]
    public async Task A_staff_cancel_refunds_a_paid_deposit_too()
    {
        using var client = await BuyerAsync();
        var order = await PaidAsync(client);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffView = await GetOrderAsync(staff, await OrderIdAsync(order.Number));

        await (await SendAsync(staff, HttpMethod.Post, $"/api/orders/{staffView.Id}/cancel", new { reason = "Machine broke down" }, IfMatch(staffView)))
            .ReadOkJsonAsync<OrderResponse>();
        var run = await Job.RunAsync(Ct);

        Assert.Equal(new DepositJobRun(0, 0, 1, 1, 0), run);
        Assert.Equal(PaymentStatus.Refunded, (await PaymentAsync()).Status);
    }

    [Fact]
    public async Task A_failing_refund_is_tried_again_from_a_minute_doubling_to_an_hour_then_fails_for_staff_to_see()
    {
        using var client = await BuyerAsync();
        var order = await PaidAsync(client);
        await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/cancel", ifMatch: $"\"{order.Version}\"");
        Fake.FailToRefund = true;

        var waits = new List<TimeSpan>();
        var runs = new List<DepositJobRun> { await Job.RunAsync(Ct) };
        var early = await Job.RunAsync(Ct);
        while ((await PaymentAsync()) is { Status: PaymentStatus.Refunding, NextRefundAt: { } next })
        {
            waits.Add(next - Api.Time.GetUtcNow());
            Api.Time.Advance(next - Api.Time.GetUtcNow());
            runs.Add(await Job.RunAsync(Ct));
        }

        Assert.Equal(new DepositJobRun(0, 0, 0, 0, 0), early);
        Assert.Equal(
            new[] { 1, 2, 4, 8, 16, 32, 60, 60, 60 }.Select(m => TimeSpan.FromMinutes(m)),
            waits);
        Assert.Equal(new DepositJobRun(0, 0, 0, 0, 1), runs[^1]);
        var failed = await PaymentAsync();
        Assert.Equal((PaymentStatus.RefundFailed, 10, (DateTimeOffset?)null), (failed.Status, failed.RefundAttempts, failed.NextRefundAt));
        Assert.Equal(new DepositJobRun(0, 0, 0, 0, 0), await Job.RunAsync(Ct));

        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var shown = await GetAsync<OrderDepositResponse>(staff, $"/api/orders/{await OrderIdAsync(order.Number)}/deposit");
        Assert.Equal(
            (PaymentStatus.RefundFailed, 10, "The fake provider was told to fail.", (DateTimeOffset?)null),
            (shown.Status, shown.RefundAttempts, shown.LastError, shown.NextRefundAt));
        Assert.DoesNotContain(await EventsAsync(order.Number), e => e.Type == OrderEventType.DepositRefunded);
    }

    [Fact]
    public async Task A_fake_payment_the_provider_no_longer_remembers_is_refunded_all_the_same()
    {
        using var client = await BuyerAsync();
        var order = await PaidAsync(client);
        await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/cancel", ifMatch: $"\"{order.Version}\"");
        // As after the API restarts: the fake's sessions are gone, its payments are not.
        await Api.QueryAsync(db => db.Payments().ExecuteUpdateAsync(set => set.SetProperty(p => p.PaymentIntentId, "pi_fake_from_before_a_restart"), Ct));

        Assert.Equal(new DepositJobRun(0, 0, 1, 1, 0), await Job.RunAsync(Ct));
    }

    [Fact]
    public async Task Staff_who_can_see_the_order_see_its_deposit_without_a_checkout_address()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        var id = await OrderIdAsync(order.Number);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var otherRegion = await ClientForAsync(Actor.OtherManager);
        var staffMade = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(customerId: Account.Id, pickupAt: Thursday8, returnAt: Friday17)));

        var shown = await GetAsync<OrderDepositResponse>(staff, $"/api/orders/{id}/deposit");
        var notTheirs = await otherRegion.GetAsync(new Uri($"/api/orders/{id}/deposit", UriKind.Relative), Ct);
        var none = await staff.GetAsync(new Uri($"/api/orders/{staffMade.Id}/deposit", UriKind.Relative), Ct);
        var customer = await client.GetAsync(new Uri($"/api/orders/{id}/deposit", UriKind.Relative), Ct);

        Assert.Equal(
            (order.Deposit!.Amount, PaymentStatus.Pending, PaymentProvider.Fake, order.Deposit.PayBy, order.Deposit.PayAtBranch, 0),
            (shown.Amount, shown.Status, shown.Provider, shown.PayBy, shown.PayAtBranch, shown.RefundAttempts));
        Assert.Equal(new DateTimeOffset(2027, 3, 1, 22, 0, 0, Auckland), shown.ChangedAt);
        await AssertProblem(notTheirs, HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(none, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal(HttpStatusCode.Unauthorized, customer.StatusCode);
    }

    /// <summary>Places an order and pays its deposit on the fake page.</summary>
    private async Task<ShopOrderResponse> PaidAsync(HttpClient client)
    {
        var order = await PlaceAsync(client);
        await (await SendAsync(client, HttpMethod.Post, $"/api/shop/fake-checkout/{(await PaymentAsync()).SessionId}/pay")).ReadOkJsonAsync<FakeCheckoutResponse>();
        Assert.Equal(PaymentStatus.Paid, (await PaymentAsync()).Status);
        return await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}");
    }

    private Task<int> OrderIdAsync(string number) =>
        Api.QueryAsync(db => db.Set<Order>().Where(o => o.Number == number).Select(o => o.Id).SingleAsync(Ct));

    private Task<List<OrderEvent>> EventsAsync(string number) =>
        Api.QueryAsync(db => db.Set<OrderEvent>()
            .Where(e => db.Set<Order>().Any(o => o.Id == e.OrderId && o.Number == number))
            .OrderBy(e => e.Id)
            .ToListAsync(Ct));

    private Task<List<Booking>> BookingsOfAsync(string number) =>
        Api.QueryAsync(db => db.Set<Booking>()
            .Where(b => db.Set<Order>().Where(o => o.Number == number).SelectMany(o => o.Lines).SelectMany(l => l.Assets).Any(a => a.BookingId == b.Id))
            .ToListAsync(Ct));
}

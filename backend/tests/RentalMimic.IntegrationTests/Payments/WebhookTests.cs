using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Payments;

/// <summary>
/// The design's M14 webhook: <c>POST /api/hooks/stripe</c> takes only signed events, handles each
/// once, records a paid session as its deposit paid when the amount matches, and confirms refunds.
/// The fake provider's payments go through the same code.
/// </summary>
public sealed class WebhookTests(ApiFactory api) : PaymentTestBase(api)
{
    private const string Hook = "/api/hooks/stripe";

    private string Secret => Api.Services.GetRequiredService<IOptions<PaymentOptions>>().Value.Fake.WebhookSecret;

    [Fact]
    public async Task A_paid_session_records_its_deposit_paid_once_with_an_event_written_as_the_customer()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        var payment = await PaymentAsync();
        var body = Completed("evt_test_paid", payment, intent: "pi_test_paid");
        Api.Time.Advance(TimeSpan.FromMinutes(3));

        var first = await PostAsync(body);
        var again = await PostAsync(body);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        var paid = await PaymentAsync();
        Assert.Equal(
            (PaymentStatus.Paid, (DateTimeOffset?)Api.Time.GetUtcNow(), (string?)"pi_test_paid", (string?)null),
            (paid.Status, paid.PaidAt, paid.PaymentIntentId, paid.CheckoutUrl));
        var recorded = Assert.Single(await Api.QueryAsync(db => db.PaymentWebhookEvents().ToListAsync(Ct)));
        Assert.Equal(("evt_test_paid", "checkout.session.completed"), (recorded.EventId, recorded.Type));
        var deposited = Assert.Single(await EventsAsync(order.Number), e => e.Type == OrderEventType.DepositPaid);
        Assert.Equal(((OrderStatus?)OrderStatus.Reserved, OrderStatus.Reserved, await LoginIdAsync()), (deposited.FromStatus, deposited.ToStatus, (int?)deposited.By));
        using var data = JsonDocument.Parse(deposited.Data!);
        Assert.Equal(order.Deposit!.Amount.Amount, data.RootElement.GetProperty("deposit").GetProperty("amount").GetString());
        Assert.Equal("The payment provider confirmed the payment.", data.RootElement.GetProperty("reason").GetString());

        var read = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}");
        Assert.Equal(
            (PaymentStatus.Paid, new DateTimeOffset(2027, 3, 1, 22, 3, 0, Auckland), (string?)null),
            (read.Deposit!.Status, read.Deposit.PaidAt, read.Deposit.CheckoutUrl));
        Assert.Equal(OrderStatus.Reserved, read.Status);
    }

    [Fact]
    public async Task A_missing_wrong_or_old_signature_or_a_changed_body_is_400_and_changes_nothing()
    {
        using var client = await BuyerAsync();
        await PlaceAsync(client);
        var body = Completed("evt_test_forged", await PaymentAsync());
        var now = Api.Time.GetUtcNow();

        var unsigned = await PostAsync(body, signature: null);
        var wrongSecret = await PostAsync(body, StripeSignature.Header(body, "whsec_someone_elses_secret", now));
        var old = await PostAsync(body, StripeSignature.Header(body, Secret, now.AddMinutes(-6)));
        var early = await PostAsync(body, StripeSignature.Header(body, Secret, now.AddMinutes(6)));
        var changed = await PostAsync(
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(body).Replace("\"paid\"", "\"paid\" ", StringComparison.Ordinal)),
            StripeSignature.Header(body, Secret, now));
        var garbled = await PostAsync(body, "t=12,v1=not-hex");
        var notAnEvent = await PostAsync("""{"hello":"there"}"""u8.ToArray());

        foreach (var refused in new[] { unsigned, wrongSecret, old, early, changed, garbled })
        {
            await AssertProblem(refused, HttpStatusCode.BadRequest, "BAD_REQUEST");
        }

        await AssertProblem(notAnEvent, HttpStatusCode.BadRequest, "BAD_REQUEST");
        Assert.Equal(PaymentStatus.Pending, (await PaymentAsync()).Status);
        Assert.Equal(0, await Api.QueryAsync(db => db.PaymentWebhookEvents().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_signature_within_five_minutes_of_the_apps_clock_is_accepted()
    {
        using var client = await BuyerAsync();
        await PlaceAsync(client);
        var body = Completed("evt_test_late_clock", await PaymentAsync());

        var accepted = await PostAsync(body, StripeSignature.Header(body, Secret, Api.Time.GetUtcNow().AddMinutes(-4)));

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(PaymentStatus.Paid, (await PaymentAsync()).Status);
    }

    [Fact]
    public async Task A_session_whose_amount_or_currency_differs_from_the_deposit_is_recorded_and_left_alone()
    {
        using var client = await BuyerAsync();
        await PlaceAsync(client);
        var payment = await PaymentAsync();
        var cents = MinorUnits.From(payment.Amount);

        var more = await PostAsync(Completed("evt_test_more", payment, amount: cents + 1));
        var less = await PostAsync(Completed("evt_test_less", payment, amount: cents - 1));
        var otherCurrency = await PostAsync(Completed("evt_test_aud", payment, currency: "aud"));
        var unpaid = await PostAsync(Completed("evt_test_unpaid", payment, paymentStatus: "unpaid"));

        Assert.All(new[] { more, less, otherCurrency, unpaid }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(PaymentStatus.Pending, (await PaymentAsync()).Status);
        Assert.Equal(4, await Api.QueryAsync(db => db.PaymentWebhookEvents().CountAsync(Ct)));
        Assert.DoesNotContain(await AllEventsAsync(), e => e.Type == OrderEventType.DepositPaid);
    }

    [Fact]
    public async Task Other_types_unknown_sessions_and_live_events_are_recorded_and_ignored()
    {
        using var client = await BuyerAsync();
        await PlaceAsync(client);
        var payment = await PaymentAsync();

        var otherType = await PostAsync(Event("evt_test_other", "payment_intent.created", new { id = "pi_test_other", amount = 5000 }));
        var unknown = await PostAsync(Completed("evt_test_unknown", payment, session: "cs_test_not_ours"));
        var live = await PostAsync(Completed("evt_test_live", payment, livemode: true));

        Assert.All(new[] { otherType, unknown, live }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(PaymentStatus.Pending, (await PaymentAsync()).Status);
        Assert.Equal(
            ["evt_test_live", "evt_test_other", "evt_test_unknown"],
            await Api.QueryAsync(db => db.PaymentWebhookEvents().Select(e => e.EventId).Order().ToListAsync(Ct)));
    }

    [Fact]
    public async Task A_deposit_expired_with_its_cancelled_order_is_still_recorded_paid()
    {
        using var client = await BuyerAsync();
        await PlaceAsync(client);
        var payment = await PaymentAsync();
        await Api.QueryAsync(db => db.Payments().ExecuteUpdateAsync(set => set.SetProperty(p => p.Status, PaymentStatus.Expired), Ct));

        await PostAsync(Completed("evt_test_late", payment, intent: "pi_test_late"));

        Assert.Equal(PaymentStatus.Paid, (await PaymentAsync()).Status);
    }

    [Fact]
    public async Task A_charge_refunded_in_full_confirms_the_refund_and_a_part_refund_changes_nothing()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        await PostAsync(Completed("evt_test_paid", await PaymentAsync(), intent: "pi_test_refund"));
        await Api.QueryAsync(db => db.Payments().ExecuteUpdateAsync(set => set.SetProperty(p => p.Status, PaymentStatus.Refunding), Ct));
        Api.Time.Advance(TimeSpan.FromMinutes(10));

        var part = await PostAsync(Event("evt_test_part", "charge.refunded", new { id = "ch_test_1", payment_intent = "pi_test_refund", refunded = false, amount_refunded = 100 }));
        var stillRefunding = (await PaymentAsync()).Status;
        var full = await PostAsync(Event("evt_test_full", "charge.refunded", new { id = "ch_test_1", payment_intent = "pi_test_refund", refunded = true }));
        var again = await PostAsync(Event("evt_test_full_again", "charge.refunded", new { id = "ch_test_1", payment_intent = "pi_test_refund", refunded = true }));

        Assert.All(new[] { part, full, again }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(PaymentStatus.Refunding, stillRefunding);
        var refunded = await PaymentAsync();
        Assert.Equal((PaymentStatus.Refunded, (DateTimeOffset?)Api.Time.GetUtcNow()), (refunded.Status, refunded.RefundedAt));
        var events = await EventsAsync(order.Number);
        Assert.Single(events, e => e.Type == OrderEventType.DepositRefunded);
        Assert.Contains("The payment provider confirmed the refund.", Assert.Single(events, e => e.Type == OrderEventType.DepositRefunded).Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deposit_returned_to_the_card_by_hand_stays_paid_when_the_provider_reports_it_refunded()
    {
        using var client = await BuyerAsync();
        _ = await PlaceAsync(client);
        await PostAsync(Completed("evt_test_paid", await PaymentAsync(), intent: "pi_test_returned"));
        await Api.QueryAsync(db => db.Payments().ExecuteUpdateAsync(set => set.SetProperty(p => p.ReturnedToCard, p => p.Amount), Ct));

        await PostAsync(Event("evt_test_full", "charge.refunded", new { id = "ch_test_1", payment_intent = "pi_test_returned", refunded = true }));

        Assert.Equal(PaymentStatus.Paid, (await PaymentAsync()).Status);
    }

    [Fact]
    public async Task Paying_on_the_fake_page_records_the_deposit_paid_through_the_webhooks_own_code()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client);
        var payment = await PaymentAsync();

        await (await SendAsync(client, HttpMethod.Post, $"/api/shop/fake-checkout/{payment.SessionId}/pay")).ReadOkJsonAsync<FakeCheckoutResponse>();

        var read = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{order.Number}");
        Assert.Equal((PaymentStatus.Paid, (string?)null), (read.Deposit!.Status, read.Deposit.CheckoutUrl));
        var recorded = Assert.Single(await Api.QueryAsync(db => db.PaymentWebhookEvents().ToListAsync(Ct)));
        Assert.StartsWith("evt_fake_", recorded.EventId, StringComparison.Ordinal);
        Assert.StartsWith("pi_fake_", (await PaymentAsync()).PaymentIntentId, StringComparison.Ordinal);
        Assert.Single(await EventsAsync(order.Number), e => e.Type == OrderEventType.DepositPaid);
    }

    [Fact]
    public async Task A_body_over_256_KB_is_refused_unread()
    {
        var body = Encoding.UTF8.GetBytes($$"""{"id":"evt_test_big","padding":"{{new string('x', PaymentWebhookEndpoints.MaxBodyBytes)}}"}""");

        var refused = await PostAsync(body);

        await AssertProblem(refused, HttpStatusCode.BadRequest, "BAD_REQUEST");
    }

    private Task<HttpResponseMessage> PostAsync(byte[] body) =>
        PostAsync(body, StripeSignature.Header(body, Secret, Api.Time.GetUtcNow()));

    private async Task<HttpResponseMessage> PostAsync(byte[] body, string? signature)
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Hook) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        if (signature is not null)
        {
            request.Headers.TryAddWithoutValidation(StripeSignature.HeaderName, signature);
        }

        return await client.SendAsync(request, Ct);
    }

    private static byte[] Completed(
        string id,
        Payment payment,
        string? intent = "pi_test_1",
        long? amount = null,
        string currency = "nzd",
        string paymentStatus = "paid",
        string? session = null,
        bool livemode = false) =>
        Event(
            id,
            "checkout.session.completed",
            new
            {
                id = session ?? payment.SessionId,
                @object = "checkout.session",
                status = "complete",
                payment_status = paymentStatus,
                amount_total = amount ?? MinorUnits.From(payment.Amount),
                currency,
                client_reference_id = payment.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                payment_intent = intent,
            },
            livemode);

    private static byte[] Event(string id, string type, object item, bool livemode = false) =>
        JsonSerializer.SerializeToUtf8Bytes(new { id, @object = "event", type, livemode, data = new { @object = item } });

    private Task<List<OrderEvent>> EventsAsync(string number) =>
        Api.QueryAsync(db => db.Set<OrderEvent>()
            .Where(e => db.Set<Order>().Any(o => o.Id == e.OrderId && o.Number == number))
            .OrderBy(e => e.Id)
            .ToListAsync(Ct));

    private Task<List<OrderEvent>> AllEventsAsync() => Api.QueryAsync(db => db.Set<OrderEvent>().ToListAsync(Ct));
}

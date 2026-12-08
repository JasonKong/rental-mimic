using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Payments;

namespace RentalMimic.UnitTests.Payments;

/// <summary>
/// What the Stripe gateway (M14) asks of Stripe and how it reads the answers, against a stand-in
/// for Stripe's API: no test ever calls Stripe or needs a key.
/// </summary>
public sealed class StripeGatewayTests
{
    private const string Key = "sk_test_unit_tests_only";
    private static readonly DateTimeOffset PayBy = new(2027, 3, 1, 9, 31, 0, TimeSpan.Zero);

    private const string OpenSession = """
        {"id":"cs_test_1","object":"checkout.session","url":"https://checkout.stripe.com/c/pay/cs_test_1","status":"open",
         "payment_status":"unpaid","client_reference_id":"7","amount_total":10868,"currency":"nzd","payment_intent":null,"expires_at":1803547860}
        """;

    [Fact]
    public async Task A_session_is_one_line_for_the_deposit_in_cents_expiring_when_asked()
    {
        var stripe = new StandIn(HttpStatusCode.OK, OpenSession);

        var session = await Gateway(stripe).CreateSessionAsync(
            new CheckoutRequest("7", 108.68m, Currency.NZD, "Deposit for Mimic Hire booking AKL01-000001", "buyer@harbour.example", "http://localhost:5190/account/orders/AKL01-000001?paid=1", "http://localhost:5190/account/orders/AKL01-000001", PayBy),
            TestContext.Current.CancellationToken);

        var request = Assert.Single(stripe.Requests);
        Assert.Equal((HttpMethod.Post, "https://api.stripe.com/v1/checkout/sessions"), (request.Method, request.Uri));
        Assert.Equal($"Bearer {Key}", request.Authorization);
        var form = request.Form;
        Assert.Equal("payment", form["mode"]);
        Assert.Equal("7", form["client_reference_id"]);
        Assert.Equal("buyer@harbour.example", form["customer_email"]);
        Assert.Equal(PayBy.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), form["expires_at"]);
        Assert.Equal("10868", form["line_items[0][price_data][unit_amount]"]);
        Assert.Equal("nzd", form["line_items[0][price_data][currency]"]);
        Assert.Equal("1", form["line_items[0][quantity]"]);
        Assert.Equal("http://localhost:5190/account/orders/AKL01-000001?paid=1", form["success_url"]);
        Assert.Equal(
            new CheckoutSession("cs_test_1", "https://checkout.stripe.com/c/pay/cs_test_1", CheckoutState.Open, false, "7", 108.68m, Currency.NZD, null, DateTimeOffset.FromUnixTimeSeconds(1803547860)),
            session);
    }

    [Fact]
    public async Task An_unknown_session_is_null_and_any_other_refusal_is_a_gateway_error_without_the_key()
    {
        const string Missing = """{"error":{"code":"resource_missing","message":"No such checkout.session: 'cs_test_x'","type":"invalid_request_error"}}""";
        const string Refused = """{"error":{"code":"amount_too_small","message":"Amount must be at least 50 cents.","type":"invalid_request_error"}}""";

        var missing = await Gateway(new StandIn(HttpStatusCode.NotFound, Missing)).GetSessionAsync("cs_test_x", TestContext.Current.CancellationToken);
        var refused = await Assert.ThrowsAsync<PaymentGatewayException>(() => Gateway(new StandIn(HttpStatusCode.BadRequest, Refused)).CreateSessionAsync(
            new CheckoutRequest("7", 0.10m, Currency.NZD, "Deposit", "buyer@harbour.example", "http://localhost/ok", "http://localhost/back", PayBy),
            TestContext.Current.CancellationToken));

        Assert.Null(missing);
        Assert.Contains("amount_too_small", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refund_names_the_payment_and_carries_the_idempotency_key()
    {
        var stripe = new StandIn(HttpStatusCode.OK, """{"id":"re_1","object":"refund","status":"succeeded","amount":10868,"currency":"nzd"}""");

        var refund = await Gateway(stripe).RefundAsync("pi_1", "payment-7", TestContext.Current.CancellationToken);

        var request = Assert.Single(stripe.Requests);
        Assert.Equal(("https://api.stripe.com/v1/refunds", "pi_1", "payment-7"), (request.Uri, request.Form["payment_intent"], request.IdempotencyKey));
        Assert.Equal(new RefundResult("re_1", "succeeded"), refund);
    }

    private static StripeGateway Gateway(StandIn stripe) =>
        new(new HttpClient(stripe), Options.Create(new PaymentOptions { Provider = PaymentProvider.Stripe, Stripe = new() { SecretKey = Key, WebhookSecret = "whsec_unit" } }));

    private sealed record Sent(HttpMethod Method, string Uri, string? Authorization, string? IdempotencyKey, Dictionary<string, string> Form);

    /// <summary>Answers every request with one status and body, and keeps what was sent.</summary>
    private sealed class StandIn(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Sent(
                request.Method,
                request.RequestUri!.GetLeftPart(UriPartial.Path),
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null,
                content.Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Select(pair => pair.Split('=', 2))
                    .ToDictionary(p => Uri.UnescapeDataString(p[0].Replace('+', ' ')), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')))));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}

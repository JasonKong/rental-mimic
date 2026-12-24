using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>
/// Every role against every settlement endpoint, for a returned order at Auckland. As with the
/// order endpoints, an order outside the user's scope is 404.
/// </summary>
public sealed class BillingAuthorizationTests(ApiFactory api) : BillingTestBase(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Rows =
    [
        //                                       Admin OwnMgr OtherMgr Staff Anon
        ("GET /orders/akl/settlement",            [200, 200, 404, 200, 401]),
        ("POST /orders/akl/charges",              [200, 200, 404, 200, 401]),
        ("DELETE /orders/akl/charges/1",          [200, 200, 404, 200, 401]),
        ("POST /orders/akl/payments",             [200, 200, 404, 200, 401]),
        ("GET /orders/akl/invoice",               [200, 200, 404, 200, 401]),
        ("GET /orders/akl/credit-notes",          [200, 200, 404, 200, 401]),
        ("POST /orders/akl/credit-notes",         [200, 200, 404, 403, 401]),
        ("GET /orders/akl/debit-notes",           [200, 200, 404, 200, 401]),
        ("POST /orders/akl/debit-notes",          [200, 200, 404, 403, 401]),
        ("POST /orders/akl/reversal",             [200, 200, 404, 403, 401]),
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var current = order;
        if (endpoint.StartsWith("DELETE", StringComparison.Ordinal))
        {
            var withCharge = await OkAsync(await AddChargeAsync(staff, order, Charge()));
            current = order with { Version = withCharge.Version };
        }

        if (endpoint.Contains("invoice", StringComparison.Ordinal) || endpoint.Contains("-notes", StringComparison.Ordinal) || endpoint.EndsWith("reversal", StringComparison.Ordinal))
        {
            var paid = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));
            var closed = await (await CloseAsync(staff, order.Id, paid.Version)).ReadOkJsonAsync<RentalMimic.Api.Modules.Orders.OrderResponse>();
            current = closed;
        }

        var creditNoteId = 0;
        if (endpoint.EndsWith("reversal", StringComparison.Ordinal))
        {
            using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
            var credited = await OkAsync(await SendAsync(
                manager, HttpMethod.Post, $"/api/orders/{order.Id}/credit-notes",
                new { reason = "Why", lines = new[] { new { kind = "Hire", index = 0, amount = 1m } } }, IfMatch(current)));
            current = current with { Version = credited.Version };
            creditNoteId = (await GetAsync<RentalMimic.Api.Modules.Billing.CreditNotesResponse>(manager, $"/api/orders/{order.Id}/credit-notes")).Notes[0].Id;
        }

        using var client = await ClientForAsync(actor);

        var response = endpoint switch
        {
            "GET /orders/akl/settlement" => await SendAsync(client, HttpMethod.Get, $"/api/orders/{order.Id}/settlement"),
            "POST /orders/akl/charges" => await AddChargeAsync(client, current, Charge()),
            "POST /orders/akl/payments" => await PayAsync(client, order.Id, current.Version, Money(10m)),
            "GET /orders/akl/invoice" => await SendAsync(client, HttpMethod.Get, $"/api/orders/{order.Id}/invoice"),
            "GET /orders/akl/credit-notes" => await SendAsync(client, HttpMethod.Get, $"/api/orders/{order.Id}/credit-notes"),
            "POST /orders/akl/credit-notes" => await SendAsync(
                client, HttpMethod.Post, $"/api/orders/{order.Id}/credit-notes",
                new { reason = "Why", lines = new[] { new { kind = "Hire", index = 0, amount = 1m } } }, IfMatch(current)),
            "GET /orders/akl/debit-notes" => await SendAsync(client, HttpMethod.Get, $"/api/orders/{order.Id}/debit-notes"),
            "POST /orders/akl/debit-notes" => await SendAsync(
                client, HttpMethod.Post, $"/api/orders/{order.Id}/debit-notes",
                new { reason = "Why", lines = new[] { new { type = "Other", description = "More", amount = 1m } } }, IfMatch(current)),
            "POST /orders/akl/reversal" => await SendAsync(
                client, HttpMethod.Post, $"/api/orders/{order.Id}/credit-notes/{creditNoteId}/reversal", new { reason = "Why" }, IfMatch(current)),
            "DELETE /orders/akl/charges/1" => await SendAsync(
                client, HttpMethod.Delete, $"/api/orders/{order.Id}/charges/{(await ChargesAsync())[0].Id}", null, IfMatch(current)),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }
}

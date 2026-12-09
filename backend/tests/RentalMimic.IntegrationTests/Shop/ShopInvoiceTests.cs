using System.Net;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Billing;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>The design's M16 on the storefront: a customer sees what their returned or closed order comes to, and reads its invoice, theirs only.</summary>
public sealed class ShopInvoiceTests(ApiFactory api) : BillingTestBase(api)
{
    private const string Buyer = "buyer@harbour.example";

    [Fact]
    public async Task A_returned_order_shows_its_charges_and_what_the_customer_owes()
    {
        var (staff, returned) = await ReturnedAsync(customerId: Account.Id);
        using var staffClient = staff;
        await OkAsync(await AddChargeAsync(staff, returned, Charge("Damage", "Bent bucket teeth", 100m)));
        using var client = await BuyerAsync();

        var order = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{returned.Number}");

        Assert.NotNull(order.Settlement);
        var settlement = order.Settlement;
        var charge = Assert.Single(settlement.Charges);
        Assert.Equal(("Bent bucket teeth", "115.00"), (charge.Description, charge.Total.Amount));
        Assert.Equal(("115.00", "658.38", null), (settlement.ChargesTotal.Amount, settlement.Balance.Amount, settlement.InvoiceNumber));
    }

    [Fact]
    public async Task A_reserved_order_has_no_settlement_yet()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(customerId: Account.Id)));
        using var client = await BuyerAsync();

        Assert.Null((await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{reserved.Number}")).Settlement);
    }

    [Fact]
    public async Task A_closed_order_has_an_invoice_the_customer_can_read()
    {
        var (staff, returned) = await ReturnedAsync(customerId: Account.Id);
        using var staffClient = staff;
        var paid = await OkAsync(await PayAsync(staff, returned.Id, (await SettlementOfAsync(staff, returned.Id)).Version, Money(543.38m)));
        await CloseAsync(staff, returned.Id, (await GetOrderAsync(staff, returned.Id)).Version);
        using var client = await BuyerAsync();

        var order = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{returned.Number}");
        var invoice = await GetAsync<InvoiceResponse>(client, $"/api/shop/orders/{returned.Number}/invoice");

        Assert.Equal(OrderStatus.Closed, order.Status);
        Assert.Equal(invoice.Number, order.Settlement!.InvoiceNumber);
        Assert.Equal((returned.Number, "543.38", "543.38"), (invoice.OrderNumber, invoice.Total.Amount, paid.Taken.Amount));
    }

    [Fact]
    public async Task Another_customers_invoice_or_an_order_without_one_is_not_found_and_a_visitor_is_signed_out()
    {
        var (staff, returned) = await ReturnedAsync(customerId: Account.Id);
        using var staffClient = staff;
        await OkAsync(await PayAsync(staff, returned.Id, (await SettlementOfAsync(staff, returned.Id)).Version, Money(543.38m)));
        await CloseAsync(staff, returned.Id, (await GetOrderAsync(staff, returned.Id)).Version);
        using var other = await BuyerAsync("other@builders.example", (await Api.CreateAccountAsync("Other Builders", "other@builders.example")).Id);
        using var owner = await BuyerAsync();
        using var visitor = CreateClient();

        await AssertProblem(await SendAsync(other, HttpMethod.Get, $"/api/shop/orders/{returned.Number}/invoice"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(await SendAsync(owner, HttpMethod.Get, "/api/shop/orders/AKL01-999999/invoice"), HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(visitor, HttpMethod.Get, $"/api/shop/orders/{returned.Number}/invoice")).StatusCode);
    }

    private async Task<HttpClient> BuyerAsync(string email = Buyer, int? customerId = null)
    {
        await Api.CreateCustomerLoginAsync(email, customerId ?? Account.Id);
        return await Api.SignedInShopClientAsync(email);
    }
}

using System.Net;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>Closing an order with a settled balance, writing a balance off, and the invoice (M16-4).</summary>
public sealed class CloseAndInvoiceTests(ApiFactory api) : BillingTestBase(api)
{
    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.Clone();
    }

    [Fact]
    public async Task An_order_that_owes_money_cannot_be_closed_and_nothing_changes()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var response = await CloseAsync(staff, order);

        await AssertProblem(response, HttpStatusCode.Conflict, "UNSETTLED");
        var problem = await ProblemAsync(response);
        Assert.Equal("621.00", problem.GetProperty("balance").GetProperty("amount").GetString());
        Assert.Equal(OrderStatus.Returned, (await GetOrderAsync(staff, order.Id)).Status);
        Assert.Empty(await InvoicesAsync());
        Assert.DoesNotContain(await EventsAsync(order.Id), e => e.Type == OrderEventType.Closed);
    }

    [Fact]
    public async Task An_order_the_branch_owes_money_on_cannot_be_closed_either_and_a_write_off_cannot_hide_it()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var charged = await OkAsync(await AddChargeAsync(staff, order, Charge(amount: 100m)));
        var paid = await OkAsync(await PayAsync(staff, order.Id, charged.Version, Money(736m)));
        var removed = await OkAsync(await SendAsync(
            staff, HttpMethod.Delete, $"/api/orders/{order.Id}/charges/{charged.Charges[0].Id}", null, $"\"{paid.Version}\""));
        Assert.Equal(Nzd("-115.00"), removed.Balance);

        var plain = await CloseAsync(staff, order.Id, removed.Version);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var written = await CloseAsync(manager, order.Id, removed.Version, WriteOff("Waive it"));

        await AssertProblem(plain, HttpStatusCode.Conflict, "UNSETTLED");
        await AssertProblem(written, HttpStatusCode.Conflict, "UNSETTLED");
        Assert.Empty(await InvoicesAsync());
    }

    [Fact]
    public async Task A_settled_order_closes_with_an_invoice_that_adds_up()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var unit = order.Lines.Single().Assets.Single(a => a.ReturnCondition == ReturnCondition.Damaged);
        var charged = await OkAsync(await AddChargeAsync(staff, order, Charge("Damage", "Bent bucket teeth", 100m, unit.AssetId)));
        var paid = await OkAsync(await PayAsync(staff, order.Id, charged.Version, Money(736m, "Payment", "Card", "RCPT-9")));

        var closed = await (await CloseAsync(staff, order.Id, paid.Version)).ReadOkJsonAsync<OrderResponse>();
        var invoice = await InvoiceOfAsync(staff, order.Id);
        var settlement = await SettlementOfAsync(staff, order.Id);

        Assert.Equal(OrderStatus.Closed, closed.Status);
        Assert.Equal(("NTH-INV-000001", order.Number, "Ana Lee"), (invoice.Number, invoice.OrderNumber, invoice.CustomerName));
        Assert.Equal(("AKL01", "Auckland", Currency.NZD, 0.15m), (invoice.BranchCode, invoice.BranchName, invoice.Currency, invoice.TaxRate));
        Assert.Equal((Nzd("540.00"), Nzd("0.00"), Nzd("540.00"), Nzd("81.00")), (invoice.Gross, invoice.Discount, invoice.Subtotal, invoice.HireTax));
        Assert.Equal((Nzd("100.00"), Nzd("15.00"), Nzd("736.00")), (invoice.ChargesNet, invoice.ChargesTax, invoice.Total));
        Assert.Equal((Nzd("0.00"), Nzd("736.00"), Nzd("0.00"), Nzd("0.00")), (invoice.DepositApplied, invoice.PaidAtBranch, invoice.RefundedAtBranch, invoice.WrittenOff));
        var line = Assert.Single(invoice.Lines);
        Assert.Equal(("EXC-17", 1, Nzd("540.00")), (line.Sku, line.Quantity, line.Net));
        Assert.Equal(["EXC-0001"], line.Units);
        var charge = Assert.Single(invoice.Charges);
        Assert.Equal((ChargeType.Damage, "Bent bucket teeth", "EXC-0001", Nzd("115.00")), (charge.Type, charge.Description, charge.AssetTag, charge.Total));
        Assert.Equal(("NTH-INV-000001", Nzd("0.00")), (settlement.InvoiceNumber, settlement.Balance));
        var events = await EventsAsync(order.Id);
        Assert.Equal(OrderEventType.Closed, events[^1].Type);
        Assert.DoesNotContain(events, e => e.Type == OrderEventType.WrittenOff);
    }

    [Fact]
    public async Task A_paid_deposit_is_applied_on_the_invoice()
    {
        var (staff, order) = await ReturnedAsync(damaged: false);
        using var guard = staff;
        await Api.QueryAsync(async db =>
        {
            db.Set<RentalMimic.Api.Modules.Payments.Payment>().Add(new RentalMimic.Api.Modules.Payments.Payment
            {
                OrderId = order.Id,
                Amount = 124.20m,
                Currency = Currency.NZD,
                Status = RentalMimic.Api.Modules.Payments.PaymentStatus.Paid,
                Provider = RentalMimic.Api.Modules.Payments.PaymentProvider.Fake,
                PayBy = DateTimeOffset.UnixEpoch,
                PaidAt = DateTimeOffset.UnixEpoch,
            });
            return await db.SaveChangesAsync(Ct);
        });
        var current = await SettlementOfAsync(staff, order.Id);
        var paid = await OkAsync(await PayAsync(staff, order.Id, current.Version, Money(496.80m)));

        _ = await (await CloseAsync(staff, order.Id, paid.Version)).ReadOkJsonAsync<OrderResponse>();

        var invoice = await InvoiceOfAsync(staff, order.Id);
        Assert.Equal((Nzd("621.00"), Nzd("124.20"), Nzd("496.80")), (invoice.Total, invoice.DepositApplied, invoice.PaidAtBranch));
    }

    [Fact]
    public async Task A_region_manager_or_an_admin_may_write_off_what_is_owed_and_the_invoice_says_so()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var paid = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(600m)));
        Assert.False((await SettlementOfAsync(staff, order.Id)).CanWriteOff);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        Assert.True((await SettlementOfAsync(manager, order.Id)).CanWriteOff);

        var response = await CloseAsync(manager, order.Id, paid.Version, WriteOff("  Goodwill, the customer is a regular  "));

        Assert.Equal(OrderStatus.Closed, (await response.ReadOkJsonAsync<OrderResponse>()).Status);
        var invoice = await InvoiceOfAsync(manager, order.Id);
        Assert.Equal((Nzd("621.00"), Nzd("600.00"), Nzd("21.00"), "Goodwill, the customer is a regular"), (invoice.Total, invoice.PaidAtBranch, invoice.WrittenOff, invoice.WriteOffReason));
        var events = await EventsAsync(order.Id);
        Assert.Equal([OrderEventType.WrittenOff, OrderEventType.Closed], events.TakeLast(2).Select(e => e.Type));
        Assert.Equal("""{"reason":"Goodwill, the customer is a regular","amount":{"amount":"21.00","currency":"NZD"}}""", events[^2].Data);
    }

    [Fact]
    public async Task An_admin_may_write_off_too_and_staff_may_not()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var byStaff = await CloseAsync(staff, order, WriteOff("Because"));
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var byAdmin = await CloseAsync(admin, order, WriteOff("Because"));

        await AssertProblem(byStaff, HttpStatusCode.Forbidden, "FORBIDDEN");
        Assert.Equal(OrderStatus.Closed, (await byAdmin.ReadOkJsonAsync<OrderResponse>()).Status);
        Assert.Equal(Nzd("621.00"), (await InvoiceOfAsync(admin, order.Id)).WrittenOff);
    }

    [Fact]
    public async Task A_write_off_needs_a_reason_and_a_balance_to_write_off()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);

        await AssertFieldError(await CloseAsync(manager, order, WriteOff("  ")), "writeOff.reason");
        await AssertFieldError(await CloseAsync(manager, order, WriteOff(new string('x', 201))), "writeOff.reason");
        var paid = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));
        await AssertFieldError(await CloseAsync(manager, order.Id, paid.Version, WriteOff("Nothing to write off")), "writeOff");
        Assert.Empty(await InvoicesAsync());
    }

    [Fact]
    public async Task Only_a_returned_order_closes()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));

        await AssertProblem(await CloseAsync(staff, reserved), HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Empty(await InvoicesAsync());
    }

    [Fact]
    public async Task Invoice_numbers_run_on_in_a_region_and_are_the_same_for_a_repeat_of_the_request()
    {
        var (staff, orders) = await ReturnedManyAsync(2);
        using var guard = staff;
        foreach (var order in orders)
        {
            _ = await PayAsync(staff, order.Id, order.Version, Money(621m));
        }

        var first = await CloseAsync(staff, order: await GetOrderAsync(staff, orders[0].Id), key: "close-1");
        var again = await CloseAsync(staff, order: orders[0], key: "close-1");
        var second = await CloseAsync(staff, await GetOrderAsync(staff, orders[1].Id));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(["NTH-INV-000001", "NTH-INV-000002"], (await InvoicesAsync()).Select(i => i.Number));
    }

    [Fact]
    public async Task An_invoice_keeps_its_figures_when_the_price_list_the_customer_and_the_product_change()
    {
        var (staff, order) = await ReturnedAsync(damaged: false);
        using var guard = staff;
        var paid = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));
        _ = await (await CloseAsync(staff, order.Id, paid.Version)).ReadOkJsonAsync<OrderResponse>();
        var before = await InvoiceOfAsync(staff, order.Id);

        await Api.QueryAsync(db => db.Set<Customer>().Where(c => c.Id == WalkIn.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "Someone Else"), Ct));
        await Api.QueryAsync(db => db.Set<RentalMimic.Api.Modules.Pricing.PriceRate>().ExecuteUpdateAsync(s => s.SetProperty(r => r.MonthRate, r => r.MonthRate + 1000m), Ct));
        var after = await InvoiceOfAsync(staff, order.Id);

        Assert.Equal(JsonSerializer.Serialize(before, TestJson.Options), JsonSerializer.Serialize(after, TestJson.Options));
        Assert.Equal("Ana Lee", after.CustomerName);
        Assert.Equal(Nzd("621.00"), after.Total);
    }

    [Fact]
    public async Task An_invoice_cannot_be_changed_or_deleted_by_the_database_or_the_app()
    {
        var (staff, order) = await ReturnedAsync(damaged: false);
        using var guard = staff;
        var paid = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));
        _ = await CloseAsync(staff, order.Id, paid.Version);

        await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE Invoices SET CustomerName = 'x'", Ct)));
        await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM Invoices", Ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Api.QueryAsync(async db =>
        {
            db.Invoices().Remove(await db.Invoices().SingleAsync(Ct));
            return await db.SaveChangesAsync(Ct);
        }));
        Assert.Equal("Ana Lee", Assert.Single(await InvoicesAsync()).CustomerName);
    }

    [Fact]
    public async Task The_database_refuses_an_invoice_that_does_not_add_up()
    {
        var (staff, order) = await ReturnedAsync(damaged: false);
        using var guard = staff;

        await Assert.ThrowsAsync<DbUpdateException>(() => Api.QueryAsync(async db =>
        {
            db.Invoices().Add(new Invoice
            {
                OrderId = order.Id,
                Number = "NTH-INV-000099",
                IssuedAt = DateTimeOffset.UnixEpoch,
                Currency = Currency.NZD,
                Gross = 100m,
                Subtotal = 100m,
                Total = 100m,
                PaidAtBranch = 50m,
            });
            return await db.SaveChangesAsync(Ct);
        }));
    }

    [Fact]
    public async Task An_order_closed_before_invoices_has_none_and_one_outside_the_scope_is_404()
    {
        var (staff, order) = await ReturnedAsync(damaged: false);
        using var guard = staff;
        await Api.QueryAsync(db => db.Set<Order>().ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Closed), Ct));
        using var other = await SignedInClientAsync(TestData.AustraliaManagerEmail);

        await AssertProblem(await staff.GetAsync(new Uri($"/api/orders/{order.Id}/invoice", UriKind.Relative), Ct), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(await other.GetAsync(new Uri($"/api/orders/{order.Id}/invoice", UriKind.Relative), Ct), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task A_customers_confirmed_login_is_emailed_its_invoice()
    {
        await Api.CreateCustomerLoginAsync("accounts@harbour.example", Account.Id);
        await Api.CreateCustomerLoginAsync("unconfirmed@harbour.example");
        var (staff, order) = await ReturnedAsync(damaged: false, customerId: Account.Id);
        using var guard = staff;
        var paid = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(543.38m)));
        Assert.Equal(Nzd("0.00"), paid.Balance);

        _ = await CloseAsync(staff, order.Id, paid.Version);

        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.InvoiceIssued);
        Assert.Equal(("accounts@harbour.example", "Your Mimic Hire invoice NTH-INV-000001"), (email.To, email.Subject));
        Assert.Contains($"/account/orders/{order.Number}/invoice", email.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_close_that_is_refused_sends_no_email()
    {
        await Api.CreateCustomerLoginAsync("accounts@harbour.example", Account.Id);
        var (staff, order) = await ReturnedAsync(customerId: Account.Id);
        using var guard = staff;

        _ = await CloseAsync(staff, order);

        Assert.DoesNotContain(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.InvoiceIssued);
    }
}

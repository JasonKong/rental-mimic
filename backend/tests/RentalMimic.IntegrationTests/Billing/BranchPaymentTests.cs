using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>Payments taken and refunds given at the branch (M16-3).</summary>
public sealed class BranchPaymentTests(ApiFactory api) : BillingTestBase(api)
{
    [Fact]
    public async Task A_payment_lowers_the_balance_and_is_recorded_with_who_took_it()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var settlement = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(200m, "Payment", "Card", "  RCPT-17 ")));

        var payment = Assert.Single(settlement.Payments);
        Assert.Equal((PaymentKind.Payment, PaymentMethod.Card, Nzd("200.00"), "RCPT-17"), (payment.Kind, payment.Method, payment.Amount, payment.Reference));
        Assert.Equal(new DateTimeOffset(Api.Time.GetUtcNow().UtcDateTime, TimeSpan.Zero).ToUniversalTime(), payment.At.ToUniversalTime());
        Assert.False(string.IsNullOrWhiteSpace(payment.TakenBy));
        Assert.Equal((Nzd("200.00"), Nzd("0.00"), Nzd("421.00")), (settlement.Taken, settlement.GivenBack, settlement.Balance));
        Assert.NotEqual(order.Version, settlement.Version);
        var last = (await EventsAsync(order.Id))[^1];
        Assert.Equal(OrderEventType.PaymentTaken, last.Type);
        Assert.Equal("""{"amount":{"amount":"200.00","currency":"NZD"},"detail":"Card, RCPT-17"}""", last.Data);
    }

    [Fact]
    public async Task A_payment_can_be_an_advance_while_the_order_is_on_rent()
    {
        using var monday = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var created = await CreateOrderAsync(monday, NewOrder());
        _ = await ConfirmedAsync(monday, created);
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, await GetOrderAsync(tuesday, created.Id));

        var settlement = await OkAsync(await PayAsync(tuesday, onRent.Id, onRent.Version, Money(300m)));

        Assert.Equal((OrderStatus.OnRent, Nzd("321.00")), (settlement.Status, settlement.Balance));
    }

    [Fact]
    public async Task A_reserved_order_takes_no_money_at_the_branch()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));

        await AssertProblem(await PayAsync(staff, reserved.Id, reserved.Version, Money(10m)), HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Empty(await BranchPaymentsAsync());
    }

    [Fact]
    public async Task A_payment_is_never_more_than_the_balance()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        await AssertFieldError(await PayAsync(staff, order.Id, order.Version, Money(621.01m)), "amount");
        var all = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));
        var nothingOwed = await PayAsync(staff, order.Id, all.Version, Money(0.01m));

        Assert.Equal(Nzd("0.00"), all.Balance);
        await AssertFieldError(nothingOwed, "amount");
        Assert.Single(await BranchPaymentsAsync());
    }

    [Fact]
    public async Task A_refund_is_only_for_money_the_branch_owes_and_never_more_than_that()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var charged = await OkAsync(await AddChargeAsync(staff, order, Charge(amount: 100m)));
        var paid = await OkAsync(await PayAsync(staff, order.Id, charged.Version, Money(736m)));
        var tooEarly = await PayAsync(staff, order.Id, paid.Version, Money(1m, "Refund"));
        var removed = await OkAsync(await SendAsync(
            staff, HttpMethod.Delete, $"/api/orders/{order.Id}/charges/{charged.Charges[0].Id}", null, IfMatch(paid)));

        var tooMuch = await PayAsync(staff, order.Id, removed.Version, Money(115.01m, "Refund"));
        var refunded = await OkAsync(await PayAsync(staff, order.Id, removed.Version, Money(115m, "Refund", "BankTransfer")));

        await AssertFieldError(tooEarly, "amount");
        Assert.Equal(Nzd("-115.00"), removed.Balance);
        await AssertFieldError(tooMuch, "amount");
        Assert.Equal((Nzd("736.00"), Nzd("115.00"), Nzd("0.00")), (refunded.Taken, refunded.GivenBack, refunded.Balance));
        Assert.Equal(OrderEventType.RefundGiven, (await EventsAsync(order.Id))[^1].Type);
        Assert.Equal(2, (await BranchPaymentsAsync()).Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10.001)]
    public async Task A_payment_has_a_positive_amount_in_cents(double amount)
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        await AssertFieldError(await PayAsync(staff, order.Id, order.Version, Money((decimal)amount)), "amount");
    }

    [Fact]
    public async Task A_reference_is_at_most_100_characters_and_the_kind_and_method_are_known()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        await AssertFieldError(await PayAsync(staff, order.Id, order.Version, Money(10m, reference: new string('x', 101))), "reference");
        await AssertProblem(await PayAsync(staff, order.Id, order.Version, Money(10m, method: "Cheque")), HttpStatusCode.BadRequest, "BAD_REQUEST");
        await AssertProblem(await PayAsync(staff, order.Id, order.Version, Money(10m, kind: "Gift")), HttpStatusCode.BadRequest, "BAD_REQUEST");
        Assert.Empty(await BranchPaymentsAsync());
    }

    [Fact]
    public async Task A_payment_sent_twice_with_one_key_is_taken_once_and_a_stale_version_is_refused()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var first = await PayAsync(staff, order.Id, order.Version, Money(100m), "pay-1");
        var second = await PayAsync(staff, order.Id, order.Version, Money(100m), "pay-1");
        var stale = await PayAsync(staff, order.Id, order.Version, Money(100m));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        Assert.Single(await BranchPaymentsAsync());
    }

    [Fact]
    public async Task What_was_taken_cannot_be_changed_or_deleted_by_the_database_or_the_app()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        _ = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(100m)));

        await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE OrderPayments SET Amount = 1", Ct)));
        await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM OrderPayments", Ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Api.QueryAsync(async db =>
        {
            var payment = await db.OrderPayments().SingleAsync(Ct);
            db.OrderPayments().Remove(payment);
            return await db.SaveChangesAsync(Ct);
        }));
        Assert.Equal(100m, Assert.Single(await BranchPaymentsAsync()).Amount);
    }
}

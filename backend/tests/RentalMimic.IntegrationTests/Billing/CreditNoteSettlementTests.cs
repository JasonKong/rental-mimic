using System.Net;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>What a credit note does to a closed order's balance, its refund, the customer's email and view (M21-3).</summary>
public sealed class CreditNoteSettlementTests(ApiFactory api) : CreditNoteTestBase(api)
{
    [Fact]
    public async Task A_credit_note_on_a_paid_order_is_owed_back_and_refunded_no_more_than_that()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;
        var credited = await IssueOkAsync(manager, order.Id, (await NotesOfAsync(manager, order.Id)).Version, "Not damaged", OfCharge(100m));

        var tooMuch = await PayAsync(manager, order.Id, credited.Version, Money(115.01m, "Refund"));
        var payment = await PayAsync(manager, order.Id, credited.Version, Money(1m));
        var refunded = await OkAsync(await PayAsync(manager, order.Id, credited.Version, Money(115m, "Refund")));
        var again = await PayAsync(manager, order.Id, refunded.Version, Money(1m, "Refund"));

        Assert.Equal((Nzd("-115.00"), Nzd("115.00"), Nzd("0.00")), (credited.Balance, credited.Credited, credited.WrittenOff));
        await AssertFieldError(tooMuch, "amount");
        await AssertProblem(payment, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Equal((Nzd("0.00"), Nzd("115.00")), (refunded.Balance, refunded.GivenBack));
        await AssertProblem(again, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Fact]
    public async Task A_credit_note_first_reduces_what_was_written_off_and_only_then_is_money_owed_back()
    {
        var (manager, order) = await ClosedWithChargeAsync(paid: 636m);
        using var guard = manager;
        var before = await SettlementOfAsync(manager, order.Id);
        var within = await IssueOkAsync(manager, order.Id, before.Version, "Part", Hire(50m));
        var beyond = await IssueOkAsync(manager, order.Id, within.Version, "More", Hire(50m));

        Assert.Equal((Nzd("0.00"), Nzd("100.00")), (before.Balance, before.WrittenOff));
        Assert.Equal((Nzd("0.00"), Nzd("42.50")), (within.Balance, within.WrittenOff));
        Assert.Equal((Nzd("-15.00"), Nzd("0.00")), (beyond.Balance, beyond.WrittenOff));
    }

    [Fact]
    public async Task The_customer_is_emailed_and_sees_the_credit_note_but_no_other_customer_does()
    {
        await Api.CreateCustomerLoginAsync("accounts@harbour.example", Account.Id);
        var stranger = await Api.CreateAccountAsync("Kauri Events", "other@example.test", 0m);
        await Api.CreateCustomerLoginAsync("other@example.test", stranger.Id);
        var (manager, order) = await ClosedWithChargeAsync(paid: 658.38m, customerId: Account.Id);
        using var guard = manager;
        var due = (await InvoiceOfAsync(manager, order.Id)).Total;
        _ = await IssueOkAsync(manager, order.Id, (await NotesOfAsync(manager, order.Id)).Version, "Not damaged", OfCharge(100m));
        using var customer = await Api.SignedInShopClientAsync("accounts@harbour.example");
        using var other = await Api.SignedInShopClientAsync("other@example.test");

        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.CreditNoteIssued);
        var notes = await GetAsync<List<CreditNoteResponse>>(customer, $"/api/shop/orders/{order.Number}/credit-notes");
        var theirs = await other.GetAsync(new Uri($"/api/shop/orders/{order.Number}/credit-notes", UriKind.Relative), Ct);
        var shopOrder = await GetAsync<ShopOrderResponse>(customer, $"/api/shop/orders/{order.Number}");

        Assert.Equal(Nzd("658.38"), due);
        Assert.Equal(("accounts@harbour.example", "Your Mimic Hire credit note NTH-CN-000001"), (email.To, email.Subject));
        Assert.Contains("We owe you 115.00 NZD", email.TextBody, StringComparison.Ordinal);
        var note = Assert.Single(notes);
        Assert.Equal((null, Nzd("115.00")), (note.IssuedByName, note.Total));
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal((Nzd("-115.00"), Nzd("115.00")), (shopOrder.Settlement!.Balance, shopOrder.Settlement.Credited));
    }
}

using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Reports;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>Debit notes and the reversal of credit notes (M22-2).</summary>
public sealed class DebitNoteTests(ApiFactory api) : CreditNoteTestBase(api)
{
    private const string Query = "from=2027-01-01&to=2027-12-31";

    private static object Damage(decimal amount, int? assetId = null) => new { type = "Damage", description = "Bent boom", amount, assetId };

    private static Task<HttpResponseMessage> DebitAsync(HttpClient client, int orderId, string version, string reason, params object[] lines) =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/debit-notes", new { reason, lines }, $"\"{version}\"");

    private static Task<HttpResponseMessage> ReverseAsync(HttpClient client, int orderId, int creditNoteId, string version, string reason = "Credited in error") =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/credit-notes/{creditNoteId}/reversal", new { reason }, $"\"{version}\"");

    private static Task<DebitNotesResponse> DebitsOfAsync(HttpClient client, int orderId) =>
        GetAsync<DebitNotesResponse>(client, $"/api/orders/{orderId}/debit-notes");

    [Fact]
    public async Task A_debit_note_is_owed_on_a_closed_order_and_paid_no_more_than_that()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;
        var unit = order.Lines[0].Assets[0];

        var debited = await OkAsync(await DebitAsync(manager, order.Id, order.Version, "Found later", Damage(40m, unit.AssetId)));
        var tooMuch = await PayAsync(manager, order.Id, debited.Version, Money(46.01m));
        var notes = await DebitsOfAsync(manager, order.Id);
        var paid = await OkAsync(await PayAsync(manager, order.Id, debited.Version, Money(46m)));

        Assert.Equal((Nzd("46.00"), Nzd("46.00")), (debited.Balance, debited.Debited));
        await AssertFieldError(tooMuch, "amount");
        var note = Assert.Single(notes.Notes);
        Assert.Equal(("NTH-DN-000001", "NTH-INV-000001", null), (note.Number, note.InvoiceNumber, note.ReversesNumber));
        Assert.Equal((Nzd("40.00"), Nzd("6.00"), Nzd("46.00")), (note.ChargesNet, note.ChargesTax, note.Total));
        Assert.Equal(unit.AssetTag, Assert.Single(note.Lines).AssetTag);
        Assert.Equal(Nzd("0.00"), paid.Balance);
        Assert.Contains(await EventsAsync(order.Id), e => e.Type == OrderEventType.DebitNoteIssued);
        Assert.Equal(Nzd("736.00"), (await InvoiceOfAsync(manager, order.Id)).Total);
    }

    [Fact]
    public async Task A_line_a_debit_note_added_can_be_credited()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;
        var debited = await OkAsync(await DebitAsync(manager, order.Id, order.Version, "Found later", Damage(40m)));

        var credited = await IssueOkAsync(manager, order.Id, debited.Version, "Not them", new { kind = "Charge", index = 1, amount = 40m });
        var lines = (await NotesOfAsync(manager, order.Id)).Lines;

        Assert.Equal((Nzd("0.00"), Nzd("46.00")), (credited.Balance, credited.Credited));
        Assert.Equal(["540.00", "100.00", "0.00"], lines.Select(l => l.Remaining.Amount));
    }

    [Fact]
    public async Task Only_the_latest_credit_note_that_still_counts_is_taken_back_and_only_once()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;
        var first = await IssueOkAsync(manager, order.Id, order.Version, "A", Hire(0.10m));
        var second = await IssueOkAsync(manager, order.Id, first.Version, "B", Hire(100m));
        var listed = await NotesOfAsync(manager, order.Id);
        var (b, a) = (listed.Notes[0], listed.Notes[1]);

        var older = await ReverseAsync(manager, order.Id, a.Id, second.Version);
        var reversed = await OkAsync(await ReverseAsync(manager, order.Id, b.Id, second.Version));
        var again = await ReverseAsync(manager, order.Id, b.Id, reversed.Version);
        var after = await NotesOfAsync(manager, order.Id);
        var debit = Assert.Single((await DebitsOfAsync(manager, order.Id)).Notes);
        var thenOlder = await OkAsync(await ReverseAsync(manager, order.Id, a.Id, reversed.Version));

        Assert.Equal(b.Id, listed.ReversibleId);
        await AssertProblem(older, HttpStatusCode.Conflict, "CONFLICT");
        await AssertProblem(again, HttpStatusCode.Conflict, "CONFLICT");
        Assert.Equal((b.Number, b.HireNet, b.HireTax, b.Total), (debit.ReversesNumber, debit.HireNet, debit.HireTax, debit.Total));
        Assert.Equal((debit.Number, a.Id), (after.Notes[0].ReversedByNumber, after.ReversibleId));
        Assert.Equal("539.90", after.Lines[0].Remaining.Amount);
        Assert.Equal((Nzd("0.00"), Nzd("0.00"), Nzd("0.00")), (thenOlder.Balance, thenOlder.Credited, thenOlder.Debited));
    }

    [Fact]
    public async Task A_debit_note_leaves_what_was_written_off_as_it_was()
    {
        var (manager, order) = await ClosedWithChargeAsync(paid: 636m);
        using var guard = manager;

        var debited = await OkAsync(await DebitAsync(manager, order.Id, order.Version, "More", Damage(40m)));

        Assert.Equal((Nzd("46.00"), Nzd("100.00")), (debited.Balance, debited.WrittenOff));
    }

    [Fact]
    public async Task A_reason_a_line_and_a_unit_of_the_order_are_required()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;

        await AssertFieldError(await DebitAsync(manager, order.Id, order.Version, "  ", Damage(1m)), "reason");
        await AssertFieldError(await DebitAsync(manager, order.Id, order.Version, "Why"), "lines");
        await AssertFieldError(await DebitAsync(manager, order.Id, order.Version, "Why", Damage(1.001m)), "lines[0].amount");
        await AssertFieldError(await DebitAsync(manager, order.Id, order.Version, "Why", Damage(1m, 999_999)), "lines[0].assetId");
        Assert.Empty((await DebitsOfAsync(manager, order.Id)).Notes);
    }

    [Fact]
    public async Task Revenue_and_receivables_follow_debit_notes_and_reversals()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;
        var debited = await OkAsync(await DebitAsync(manager, order.Id, order.Version, "More", Damage(40m)));
        var owing = await GetAsync<ReceivablesReportResponse>(manager, $"/api/reports/receivables?{Query}");
        var credited = await IssueOkAsync(manager, order.Id, debited.Version, "Part", Hire(100m), new { kind = "Charge", index = 1, amount = 40m });
        var credit = (await NotesOfAsync(manager, order.Id)).Notes[0];
        _ = await OkAsync(await ReverseAsync(manager, order.Id, credit.Id, credited.Version));

        var report = await GetAsync<RevenueReportResponse>(manager, $"/api/reports/revenue?{Query}");

        var nzd = report.Currencies.Single(c => c.Currency == RentalMimic.Api.Modules.Branches.Currency.NZD);
        Assert.Equal(("180.00", "140.00", "680.00"), (nzd.Totals.Debited, nzd.Totals.Credited, nzd.Totals.Revenue));
        Assert.Equal("540.00", Assert.Single(nzd.Categories).Hire);
        Assert.Equal([("Damage", "40.00")], nzd.Charges.Where(c => c.Type == "Damage").Select(c => (c.Type, c.Net)));
        var row = Assert.Single(owing.Rows.Items);
        Assert.Equal((ReceivableKind.Owing, "46.00"), (row.Kind, row.Balance));
    }

    [Fact]
    public async Task The_customer_is_emailed_and_sees_the_debit_note_but_no_other_customer_does()
    {
        await Api.CreateCustomerLoginAsync("accounts@harbour.example", Account.Id);
        var stranger = await Api.CreateAccountAsync("Kauri Events", "other@example.test", 0m);
        await Api.CreateCustomerLoginAsync("other@example.test", stranger.Id);
        var (manager, order) = await ClosedWithChargeAsync(paid: 658.38m, customerId: Account.Id);
        using var guard = manager;
        _ = await OkAsync(await DebitAsync(manager, order.Id, order.Version, "Bent boom", Damage(40m)));
        using var customer = await Api.SignedInShopClientAsync("accounts@harbour.example");
        using var other = await Api.SignedInShopClientAsync("other@example.test");

        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.DebitNoteIssued);
        var notes = await GetAsync<List<DebitNoteResponse>>(customer, $"/api/shop/orders/{order.Number}/debit-notes");
        var theirs = await other.GetAsync(new Uri($"/api/shop/orders/{order.Number}/debit-notes", UriKind.Relative), Ct);

        Assert.Equal("Your Mimic Hire debit note NTH-DN-000001", email.Subject);
        Assert.Contains("You now owe 46.00 NZD", email.TextBody, StringComparison.Ordinal);
        Assert.Null(Assert.Single(notes).IssuedByName);
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
    }

    [Fact]
    public async Task The_database_refuses_to_change_or_remove_a_debit_note()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;
        _ = await OkAsync(await DebitAsync(manager, order.Id, order.Version, "More", Damage(1m)));

        var update = await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE [DebitNotes] SET [Reason] = 'x'", Ct)));
        var delete = await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM [DebitNotes]", Ct)));

        Assert.Equal((51009, 51009), (update.Number, delete.Number));
    }
}

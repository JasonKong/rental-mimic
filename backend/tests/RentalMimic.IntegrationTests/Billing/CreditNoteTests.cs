using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>Credit notes on the invoice of a closed order (M21-2).</summary>
public sealed class CreditNoteTests(ApiFactory api) : CreditNoteTestBase(api)
{
    [Fact]
    public async Task An_admin_credits_part_of_an_invoice_and_the_rest_is_what_is_left()
    {
        var (admin, order) = await ClosedWithChargeAsync();
        using var guard = admin;
        var before = await NotesOfAsync(admin, order.Id);

        var after = await IssueOkAsync(admin, order.Id, before.Version, "Billed a day too long", Hire(180m), OfCharge(100m));
        var notes = await NotesOfAsync(admin, order.Id);

        Assert.Equal(["540.00", "100.00"], before.Lines.Select(l => l.Remaining.Amount));
        var note = Assert.Single(notes.Notes);
        Assert.Equal(("NTH-CN-000001", "NTH-INV-000001", "Billed a day too long"), (note.Number, note.InvoiceNumber, note.Reason));
        Assert.Equal((Nzd("180.00"), Nzd("27.00"), Nzd("100.00"), Nzd("15.00"), Nzd("322.00")),
            (note.HireNet, note.HireTax, note.ChargesNet, note.ChargesTax, note.Total));
        Assert.Equal(["360.00", "0.00"], notes.Lines.Select(l => l.Remaining.Amount));
        Assert.Equal(["180.00", "100.00"], notes.Lines.Select(l => l.Credited.Amount));
        Assert.Equal(after.Version, notes.Version);
        Assert.Contains(await EventsAsync(order.Id), e => e.Type == OrderEventType.CreditNoteIssued);
        Assert.Equal(Nzd("736.00"), (await InvoiceOfAsync(admin, order.Id)).Total);
    }

    [Fact]
    public async Task No_line_is_credited_beyond_what_it_billed_and_a_refused_note_takes_no_number()
    {
        var (admin, order) = await ClosedWithChargeAsync();
        using var guard = admin;
        var first = await IssueOkAsync(admin, order.Id, (await NotesOfAsync(admin, order.Id)).Version, "Part", Hire(500m));

        var tooMuch = await IssueAsync(admin, order.Id, first.Version, "More", OfCharge(1m), Hire(40.01m));
        var missing = await IssueAsync(admin, order.Id, first.Version, "No such", new { kind = "Charge", index = 3, amount = 1m });
        var next = await IssueOkAsync(admin, order.Id, first.Version, "The rest", Hire(40m));

        await AssertFieldError(tooMuch, "lines[1].amount");
        await AssertFieldError(missing, "lines[0].amount");
        Assert.Equal(["NTH-CN-000001", "NTH-CN-000002"], (await NotesAsync()).Select(n => n.Number));
        Assert.Equal(621m, (await NotesAsync()).Sum(n => n.Total));
    }

    [Fact]
    public async Task A_reason_and_a_line_are_required()
    {
        var (admin, order) = await ClosedWithChargeAsync();
        using var guard = admin;
        var version = (await NotesOfAsync(admin, order.Id)).Version;

        await AssertFieldError(await IssueAsync(admin, order.Id, version, "  ", Hire(1m)), "reason");
        await AssertFieldError(await IssueAsync(admin, order.Id, version, "Why"), "lines");
        Assert.Empty(await NotesAsync());
    }

    [Fact]
    public async Task An_order_with_no_invoice_has_no_credit_notes()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        using var admin = await SignedInClientAsync(TestData.NorthManagerEmail);

        var list = await SendAsync(admin, HttpMethod.Get, $"/api/orders/{order.Id}/credit-notes");
        var issue = await IssueAsync(admin, order.Id, order.Version, "Why", Hire(1m));

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        await AssertProblem(issue, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Fact]
    public async Task Of_two_credit_notes_racing_for_the_same_line_one_is_issued_and_numbers_have_no_gap()
    {
        var (admin, order) = await ClosedWithChargeAsync();
        using var guard = admin;
        var version = (await NotesOfAsync(admin, order.Id)).Version;

        var responses = await Task.WhenAll(
            IssueAsync(admin, order.Id, version, "A", Hire(540m)),
            IssueAsync(admin, order.Id, version, "B", Hire(540m)));
        var next = await IssueOkAsync(admin, order.Id, (await NotesOfAsync(admin, order.Id)).Version, "Charge", OfCharge(100m));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.BadRequest);
        Assert.Equal(["NTH-CN-000001", "NTH-CN-000002"], (await NotesAsync()).Select(n => n.Number));
    }

    [Fact]
    public async Task The_database_refuses_to_change_or_remove_a_credit_note()
    {
        var (admin, order) = await ClosedWithChargeAsync();
        using var guard = admin;
        _ = await IssueOkAsync(admin, order.Id, (await NotesOfAsync(admin, order.Id)).Version, "Part", Hire(1m));

        var update = await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE [CreditNotes] SET [Reason] = 'x'", Ct)));
        var delete = await Assert.ThrowsAsync<SqlException>(() => Api.QueryAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM [CreditNotes]", Ct)));

        Assert.Equal((51003, 51003), (update.Number, delete.Number));
    }
}

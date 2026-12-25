using System.Net;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Reports;
using RentalMimic.IntegrationTests.Billing;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>What the reports make of credit notes issued through the API (M21-4).</summary>
public sealed class CreditNoteReportTests(ApiFactory api) : CreditNoteTestBase(api)
{
    private string Query => $"from=2027-03-01&to=2027-03-07&branchId={World.Auckland.Id}";

    private static async Task<RevenueReportResponse> RevenueAsync(HttpClient client, string query) =>
        await (await SendAsync(client, HttpMethod.Get, $"/api/reports/revenue?{query}")).ReadOkJsonAsync<RevenueReportResponse>();

    private static async Task<ReceivablesReportResponse> ReceivablesAsync(HttpClient client, string query) =>
        await (await SendAsync(client, HttpMethod.Get, $"/api/reports/receivables?{query}")).ReadOkJsonAsync<ReceivablesReportResponse>();

    [Fact]
    public async Task Revenue_takes_off_what_was_credited_in_the_period_by_category_and_charge_type()
    {
        var (manager, order) = await ClosedWithChargeAsync();
        using var guard = manager;
        _ = await IssueOkAsync(manager, order.Id, (await NotesOfAsync(manager, order.Id)).Version, "Part", Hire(40m), OfCharge(100m));

        var report = await RevenueAsync(manager, Query);

        var nzd = report.Currencies.Single(c => c.Currency == Currency.NZD);
        Assert.Equal(new RevenueFigures(1, "540.00", "100.00", "0.00", "140.00", "500.00", "75.00", "0.00"), nzd.Totals);
        Assert.Equal([("Excavators", "500.00")], nzd.Categories.Select(c => (c.Category, c.Hire)));
        Assert.Equal([("Cleaning", "0.00")], nzd.Charges.Select(c => (c.Type, c.Net)));
    }

    [Fact]
    public async Task Receivables_shows_what_is_still_written_off_and_then_what_is_owed_back_until_it_is_refunded()
    {
        var (manager, order) = await ClosedWithChargeAsync(paid: 636m);
        using var guard = manager;
        var first = await IssueOkAsync(manager, order.Id, (await NotesOfAsync(manager, order.Id)).Version, "Part", Hire(50m));
        var within = await ReceivablesAsync(manager, Query);
        var second = await IssueOkAsync(manager, order.Id, first.Version, "More", Hire(50m));
        var beyond = await ReceivablesAsync(manager, Query);
        _ = await OkAsync(await PayAsync(manager, order.Id, second.Version, Money(15m, "Refund")));
        var refunded = await ReceivablesAsync(manager, Query);

        var written = Assert.Single(within.Rows.Items);
        Assert.Equal((ReceivableKind.WrittenOff, "42.50"), (written.Kind, written.Balance));
        Assert.Empty(within.RefundsDue);
        Assert.Empty(beyond.Rows.Items);
        var due = Assert.Single(beyond.RefundsDue);
        Assert.Equal((ReceivableKind.RefundDue, "15.00"), (due.Kind, due.Balance));
        Assert.Equal([(Currency.NZD, 1, "15.00")], beyond.RefundTotals.Select(t => (t.Currency, t.Orders, t.Amount)));
        Assert.Empty(refunded.RefundsDue);
        Assert.Empty(refunded.Rows.Items);
    }

    [Fact]
    public async Task Repairs_counts_as_charged_the_damage_charge_less_what_was_credited_from_it()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var unit = order.Lines.Single().Assets.Single().AssetId;
        var charged = await OkAsync(await AddChargeAsync(staff, order, Charge("Damage", "Bent teeth", 100m, unit)));
        var paid = await OkAsync(await PayAsync(staff, order.Id, charged.Version, Money(736m)));
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        _ = await CloseAsync(manager, order.Id, paid.Version);
        var repair = (await GetAsync<List<RepairResponse>>(manager, $"/api/orders/{order.Id}/repairs")).Single();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(
            manager, HttpMethod.Post, $"/api/repairs/{repair.Id}/close", new { outcome = RepairOutcome.Repaired, cost = 150m }, $"\"{repair.Version}\"")).StatusCode);
        _ = await IssueOkAsync(manager, order.Id, (await NotesOfAsync(manager, order.Id)).Version, "Fair wear", OfCharge(30m));

        var report = await (await SendAsync(manager, HttpMethod.Get, $"/api/reports/repairs?{Query}")).ReadOkJsonAsync<RepairsReportResponse>();

        var figures = Assert.Single(report.Totals).Figures;
        Assert.Equal(("150.00", "70.00", "80.00"), (figures.Cost, figures.Charged, figures.NotRecovered));
    }
}

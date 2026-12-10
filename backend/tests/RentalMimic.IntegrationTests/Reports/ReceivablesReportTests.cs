using System.Net;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Reports;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>The design's M17 receivables report: balances read through the settlement code, aged from the return.</summary>
public sealed class ReceivablesReportTests(ApiFactory api) : ReportsTestBase(api)
{
    private static async Task<ReceivablesReportResponse> ReceivablesAsync(HttpClient client, string query = "") =>
        await (await GetReportAsync(client, "receivables", query)).ReadOkJsonAsync<ReceivablesReportResponse>(HttpStatusCode.OK);

    [Fact]
    public async Task A_returned_order_that_owes_is_listed_with_its_age_and_the_settlement_balance()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var settlement = await SettlementOfAsync(staff, order.Id);
        Api.Time.Advance(TimeSpan.FromDays(10));
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await ReceivablesAsync(admin);

        var row = Assert.Single(report.Rows.Items);
        Assert.Equal((order.Id, ReceivableKind.Owing, 10, AgeBucket.Days8To30, settlement.Balance.Amount), (row.OrderId, row.Kind, row.AgeDays, row.Bucket, row.Balance));
        var total = Assert.Single(report.Totals);
        Assert.Equal((Currency.NZD, 1, settlement.Balance.Amount), (total.Currency, total.Orders, total.Balance));
        Assert.Equal(1, total.Buckets.Single(b => b.Bucket == AgeBucket.Days8To30).Orders);
    }

    [Fact]
    public async Task An_order_paid_in_full_is_not_listed()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        _ = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        Assert.Empty((await ReceivablesAsync(admin)).Rows.Items);
    }

    [Fact]
    public async Task A_closed_order_that_was_written_off_is_listed_for_what_was_written_off()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var paid = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(600m)));
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        _ = await CloseAsync(manager, order.Id, paid.Version, WriteOff("Goodwill"));

        var row = Assert.Single((await ReceivablesAsync(manager)).Rows.Items);

        Assert.Equal((ReceivableKind.WrittenOff, "21.00"), (row.Kind, row.Balance));
    }

    [Fact]
    public async Task The_total_is_the_sum_of_the_orders_settlement_balances_and_the_oldest_debt_comes_first()
    {
        var (staff, orders) = await ReturnedManyAsync(3);
        using var guard = staff;
        _ = await OkAsync(await PayAsync(staff, orders[1].Id, orders[1].Version, Money(100m)));
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await ReceivablesAsync(admin);

        var balances = new List<decimal>();
        foreach (var order in orders)
        {
            balances.Add(decimal.Parse((await SettlementOfAsync(staff, order.Id)).Balance.Amount, System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal(balances.Sum().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), Assert.Single(report.Totals).Balance);
        Assert.Equal(3, report.Rows.Total);
        Assert.Equal(report.Rows.Items.Select(r => r.AgeDays).OrderByDescending(a => a), report.Rows.Items.Select(r => r.AgeDays));
    }

    [Fact]
    public async Task A_region_manager_sees_only_their_own_regions_debts()
    {
        var (staff, _) = await ReturnedAsync();
        using var guard = staff;
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);
        using var north = await SignedInClientAsync(TestData.NorthManagerEmail);

        Assert.Empty((await ReceivablesAsync(australia)).Rows.Items);
        Assert.Single((await ReceivablesAsync(north)).Rows.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await GetReportAsync(australia, "receivables", $"branchId={World.Auckland.Id}")).StatusCode);
    }
}

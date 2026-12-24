using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Reports;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>The design's M17 revenue report, against orders closed through the API.</summary>
public sealed class RevenueReportTests(ApiFactory api) : ReportsTestBase(api)
{
    private string AucklandQuery => $"{Week}&branchId={World.Auckland.Id}";

    private static async Task<RevenueReportResponse> RevenueAsync(HttpClient client, string query) =>
        await (await GetReportAsync(client, "revenue", query)).ReadOkJsonAsync<RevenueReportResponse>(HttpStatusCode.OK);

    /// <summary>A returned order with a 100.00 cleaning charge, paid in full and closed on Thursday 4 March.</summary>
    private async Task CloseWithChargeAsync(string writeOffReason = "")
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var charged = await OkAsync(await AddChargeAsync(staff, order, Charge("Cleaning", "Mud", 100m)));
        var paid = await OkAsync(await PayAsync(staff, order.Id, charged.Version, Money(716m)));
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        _ = await CloseAsync(manager, order.Id, paid.Version, writeOffReason.Length == 0 ? null : WriteOff(writeOffReason));
    }

    [Fact]
    public async Task A_closed_order_is_revenue_before_tax_with_the_tax_beside_it()
    {
        await CloseWithChargeAsync("Goodwill");
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RevenueAsync(admin, AucklandQuery);

        var nzd = Assert.Single(report.Currencies, c => c.Currency == Currency.NZD);
        Assert.Equal(new RevenueFigures(1, "540.00", "100.00", "0.00", "0.00", "640.00", "96.00", "20.00"), nzd.Totals);
        Assert.Equal(["2027-03"], nzd.Months.Select(m => m.Month));
        Assert.Equal(nzd.Totals, Assert.Single(nzd.Months).Figures);
        Assert.Equal(["AKL01"], nzd.Branches.Select(b => b.BranchCode));
        Assert.Equal([("Excavators", "540.00")], nzd.Categories.Select(c => (c.Category, c.Hire)));
        Assert.Equal([("Cleaning", "100.00")], nzd.Charges.Select(c => (c.Type, c.Net)));
        Assert.Equal([("Cash", "716.00", "0.00")], nzd.Payments.Select(p => (p.Method, p.Taken, p.GivenBack)));
    }

    [Fact]
    public async Task A_product_moved_to_another_category_changes_no_past_invoice()
    {
        await CloseWithChargeAsync("Goodwill");
        var loaders = await Api.CreateCategoryAsync("Loaders");
        await Api.QueryAsync(async db =>
        {
            await db.Set<Product>().Where(p => p.Id == Mini.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.CategoryId, loaders.Id), Ct);
            return 0;
        });
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RevenueAsync(admin, AucklandQuery);

        Assert.Equal(["Excavators"], report.Currencies.Single(c => c.Currency == Currency.NZD).Categories.Select(c => c.Category));
    }

    [Fact]
    public async Task An_invoice_without_a_recorded_category_is_put_under_not_recorded()
    {
        await CloseWithChargeAsync("Goodwill");
        await Api.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("DISABLE TRIGGER [Invoices_InsertOnly] ON [Invoices]", Ct);
            await db.Database.ExecuteSqlRawAsync("UPDATE [Invoices] SET [Lines] = REPLACE([Lines], '\"category\":\"Excavators\"', '\"category\":null')", Ct);
            await db.Database.ExecuteSqlRawAsync("ENABLE TRIGGER [Invoices_InsertOnly] ON [Invoices]", Ct);
            return 0;
        });
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RevenueAsync(admin, AucklandQuery);

        Assert.Equal([("Not recorded", "540.00")], report.Currencies.Single(c => c.Currency == Currency.NZD).Categories.Select(c => (c.Category, c.Hire)));
    }

    [Fact]
    public async Task A_period_that_does_not_hold_the_invoice_has_no_revenue()
    {
        await CloseWithChargeAsync("Goodwill");
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RevenueAsync(admin, $"from=2027-03-05&to=2027-03-31&branchId={World.Auckland.Id}");

        Assert.Equal(new RevenueFigures(0, "0.00", "0.00", "0.00", "0.00", "0.00", "0.00", "0.00"), Assert.Single(report.Currencies).Totals);
    }

    [Fact]
    public async Task Money_is_never_added_across_currencies()
    {
        await CloseWithChargeAsync("Goodwill");
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RevenueAsync(admin, Week);

        Assert.Equivalent(new[] { Currency.NZD, Currency.AUD }, report.Currencies.Select(c => c.Currency).ToArray());
        Assert.Equal(1, report.Currencies.Single(c => c.Currency == Currency.NZD).Totals.Invoices);
        Assert.Equal(0, report.Currencies.Single(c => c.Currency == Currency.AUD).Totals.Invoices);
    }

    [Fact]
    public async Task The_other_regions_manager_is_not_told_about_this_region()
    {
        await CloseWithChargeAsync("Goodwill");
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);

        var report = await RevenueAsync(australia, Week);

        Assert.Equal([Currency.AUD], report.Currencies.Select(c => c.Currency));
        await AssertProblem(await GetReportAsync(australia, "revenue", AucklandQuery), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    private static Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code) =>
        ProblemDetailsTests.AssertProblem(response, status, code);
}

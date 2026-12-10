using System.Net;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Reports;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>The design's M20 repairs report, against repairs opened by check-in and closed through the API.</summary>
public sealed class RepairsReportTests(ApiFactory api) : ReportsTestBase(api)
{
    private string AucklandQuery => $"{Week}&branchId={World.Auckland.Id}";

    private static async Task<RepairsReportResponse> RepairsAsync(HttpClient client, string query) =>
        await (await GetReportAsync(client, "repairs", query)).ReadOkJsonAsync<RepairsReportResponse>(HttpStatusCode.OK);

    private async Task<RepairResponse> OpenRepairOfAsync(HttpClient client, OrderResponse order) =>
        (await GetAsync<List<RepairResponse>>(client, $"/api/orders/{order.Id}/repairs")).Single();

    private static Task<HttpResponseMessage> CloseRepairAsync(HttpClient client, RepairResponse repair, object body) =>
        SendAsync(client, HttpMethod.Post, $"/api/repairs/{repair.Id}/close", body, $"\"{repair.Version}\"");

    /// <summary>A damaged return with a damage charge of <paramref name="charge"/>, and its repair closed at <paramref name="cost"/>.</summary>
    private async Task ClosedWithChargeAsync(decimal charge, decimal cost, RepairOutcome outcome = RepairOutcome.Repaired)
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var unit = order.Lines.Single().Assets.Single().AssetId;
        await OkAsync(await AddChargeAsync(staff, order, Charge("Damage", "Bent bucket teeth", charge, unit)));
        var repair = await OpenRepairOfAsync(staff, order);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        Assert.Equal(HttpStatusCode.OK, (await CloseRepairAsync(manager, repair, new { outcome, cost })).StatusCode);
    }

    [Fact]
    public async Task A_repair_dearer_than_the_damage_charge_leaves_the_difference_unrecovered()
    {
        await ClosedWithChargeAsync(charge: 100m, cost: 150m);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RepairsAsync(admin, AucklandQuery);

        var nzd = Assert.Single(report.Totals);
        Assert.Equal((Currency.NZD, new RepairFigures(1, 0, 0, "150.00", "100.00", "50.00")), (nzd.Currency, nzd.Figures));
        var row = Assert.Single(report.Rows.Items);
        Assert.Equal(("AKL01", "EXC-17", new RepairFigures(1, 0, 0, "150.00", "100.00", "50.00")), (row.BranchCode, row.Sku, row.Figures));
        Assert.Equal(0, report.OpenRepairs);
    }

    [Fact]
    public async Task A_damage_charge_above_the_cost_leaves_nothing_unrecovered_and_a_retirement_is_counted()
    {
        await ClosedWithChargeAsync(charge: 300m, cost: 150m, RepairOutcome.Retired);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RepairsAsync(admin, AucklandQuery);

        Assert.Equal(new RepairFigures(1, 1, 0, "150.00", "300.00", "0.00"), Assert.Single(report.Totals).Figures);
    }

    [Fact]
    public async Task A_repair_opened_by_hand_has_no_charge_and_a_repair_without_a_cost_costs_nothing()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var repair = await (await SendAsync(staff, HttpMethod.Post, $"/api/assets/{AucklandMinis[0].Id}/repairs", new { description = "Leak" }))
            .ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await CloseRepairAsync(staff, repair, new { outcome = RepairOutcome.Repaired })).StatusCode);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RepairsAsync(admin, AucklandQuery);

        Assert.Equal(new RepairFigures(1, 0, 0, "0.00", "0.00", "0.00"), Assert.Single(report.Totals).Figures);
    }

    [Fact]
    public async Task The_days_out_run_from_the_day_it_opened_to_the_day_it_closed_and_an_open_repair_is_only_counted_as_open()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var repair = await (await SendAsync(staff, HttpMethod.Post, $"/api/assets/{AucklandMinis[0].Id}/repairs", new { description = "Leak" }))
            .ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);
        await (await SendAsync(staff, HttpMethod.Post, $"/api/assets/{AucklandMinis[1].Id}/repairs", new { description = "Cracked" }))
            .ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);
        using var later = await LaterAsync(TimeSpan.FromDays(2));
        Assert.Equal(HttpStatusCode.OK, (await CloseRepairAsync(later, repair, new { outcome = RepairOutcome.Repaired, cost = 40m })).StatusCode);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RepairsAsync(admin, AucklandQuery);

        Assert.Equal(new RepairFigures(1, 0, 2, "40.00", "0.00", "40.00"), Assert.Single(report.Totals).Figures);
        Assert.Equal(1, report.OpenRepairs);
    }

    [Fact]
    public async Task A_period_that_does_not_hold_the_closing_has_no_rows()
    {
        await ClosedWithChargeAsync(100m, 150m);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await RepairsAsync(admin, $"from=2027-03-08&to=2027-03-31&branchId={World.Auckland.Id}");

        Assert.Empty(report.Totals);
        Assert.Empty(report.Rows.Items);
    }

    [Fact]
    public async Task Each_currency_has_its_own_totals_and_the_other_regions_manager_is_not_told_about_this_region()
    {
        await ClosedWithChargeAsync(100m, 150m);
        var sydney = await Api.QueryAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
            db.Set<Asset>().Where(a => a.BranchId == World.Sydney.Id), Ct));
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);
        var repair = await (await SendAsync(australia, HttpMethod.Post, $"/api/assets/{sydney.Id}/repairs", new { description = "Leak" }))
            .ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await CloseRepairAsync(australia, repair, new { outcome = RepairOutcome.Repaired, cost = 70m })).StatusCode);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var all = await RepairsAsync(admin, Week);
        var own = await RepairsAsync(australia, Week);

        Assert.Equal([(Currency.NZD, "150.00"), (Currency.AUD, "70.00")], all.Totals.OrderBy(t => t.Currency == Currency.AUD).Select(t => (t.Currency, t.Figures.Cost)));
        Assert.Equal([(Currency.AUD, "70.00")], own.Totals.Select(t => (t.Currency, t.Figures.Cost)));
        await AssertProblem(await GetReportAsync(australia, "repairs", AucklandQuery), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task The_csv_has_a_row_for_each_product_at_each_branch_with_the_same_figures()
    {
        await ClosedWithChargeAsync(100m, 150m);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/reports/repairs?{AucklandQuery}", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Accept", "text/csv");

        using var response = await admin.SendAsync(request, Ct);

        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        var text = (await response.Content.ReadAsStringAsync(Ct)).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Branch code,Branch,SKU,Product,Currency,Repairs,Retired,Days out,Cost,Charged,Not recovered", text[0]);
        Assert.Equal("AKL01,Auckland,EXC-17,1.7 t mini excavator,NZD,1,0,0,150.00,100.00,50.00", text[1]);
        Assert.Equal(2, text.Length);
    }
}

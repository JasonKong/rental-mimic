using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>The design's M17 utilisation report, against orders built through the API.</summary>
public sealed class UtilisationReportTests(ApiFactory api) : ReportsTestBase(api)
{
    private static readonly TimeSpan Auckland = TimeSpan.FromHours(13);

    private string AucklandQuery => $"{Week}&branchId={World.Auckland.Id}";

    [Fact]
    public async Task A_returned_hire_shows_its_days_against_the_units_available()
    {
        var (staff, _) = await ReturnedAsync(damaged: false);
        using var guard = staff;
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await UtilisationAsync(admin, AucklandQuery);

        var mini = report.Rows.Items.Single(r => r.Sku == "EXC-17");
        var loader = report.Rows.Items.Single(r => r.Sku == "LDR-10");
        Assert.Equal((2, 14.00m), (mini.Units, mini.AvailableUnitDays));
        // Tuesday 08:00 to Thursday 17:00 at Auckland: 2 days and 9 hours.
        Assert.Equal((2.38m, 0.1696m), (mini.HiredUnitDays, mini.Utilisation));
        Assert.Equal((1, 7.00m, 0.00m, 0m), (loader.Units, loader.AvailableUnitDays, loader.HiredUnitDays, loader.Utilisation));
        Assert.Equal((21.00m, 2.38m), (report.Totals.AvailableUnitDays, report.Totals.HiredUnitDays));
    }

    [Fact]
    public async Task A_unit_sent_for_repair_when_it_came_back_is_unavailable_from_then_on()
    {
        var (staff, _) = await ReturnedAsync();
        using var guard = staff;
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await UtilisationAsync(admin, AucklandQuery);

        // EXC-0001 left service when it came back, Thursday 17:00: 3 days and 7 hours of the week are lost.
        Assert.Equal(10.71m, report.Rows.Items.Single(r => r.Sku == "EXC-17").AvailableUnitDays);
    }

    [Fact]
    public async Task A_period_cut_through_a_booking_counts_only_the_days_inside_it()
    {
        var (staff, _) = await ReturnedAsync();
        using var guard = staff;
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var wednesday = await UtilisationAsync(admin, $"from=2027-03-03&to=2027-03-03&branchId={World.Auckland.Id}");
        var friday = await UtilisationAsync(admin, $"from=2027-03-05&to=2027-03-05&branchId={World.Auckland.Id}");

        Assert.Equal((2.00m, 1.00m), (wednesday.Rows.Items.Single(r => r.Sku == "EXC-17").AvailableUnitDays, wednesday.Rows.Items.Single(r => r.Sku == "EXC-17").HiredUnitDays));
        Assert.Equal(0.00m, friday.Rows.Items.Single(r => r.Sku == "EXC-17").HiredUnitDays);
    }

    [Fact]
    public async Task A_unit_that_was_under_repair_is_available_only_before_it_went()
    {
        var wednesday = new DateTimeOffset(2027, 3, 3, 0, 0, 0, Auckland);
        await ChangeStatusAsync("EXC-0002", AssetStatus.InService, AssetStatus.UnderRepair, wednesday);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await UtilisationAsync(admin, AucklandQuery);

        // EXC-0001 all seven days, EXC-0002 Monday and Tuesday.
        Assert.Equal(9.00m, report.Rows.Items.Single(r => r.Sku == "EXC-17").AvailableUnitDays);
    }

    [Fact]
    public async Task A_maintenance_block_takes_the_unit_out_of_the_available_time()
    {
        var friday = new DateTimeOffset(2027, 3, 5, 0, 0, 0, Auckland);
        var unit = await Api.QueryAsync(db => db.Set<Asset>().SingleAsync(a => a.AssetTag == "EXC-0001", Ct));
        await Api.SaveAsync(new Booking
        {
            GroupId = Guid.NewGuid(),
            AssetId = unit.Id,
            Kind = BookingKind.Maintenance,
            StartAt = friday,
            EndAt = friday.AddDays(1),
            BlockedUntil = friday.AddDays(1),
        });
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await UtilisationAsync(admin, AucklandQuery);

        Assert.Equal(13.00m, report.Rows.Items.Single(r => r.Sku == "EXC-17").AvailableUnitDays);
    }

    [Fact]
    public async Task A_cancelled_order_is_not_hire()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var order = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        await SendAsync(staff, HttpMethod.Post, $"/api/orders/{order.Id}/cancel", new { }, IfMatch(await GetOrderAsync(staff, order.Id)));
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var report = await UtilisationAsync(admin, AucklandQuery);

        Assert.Equal(0.00m, report.Rows.Items.Single(r => r.Sku == "EXC-17").HiredUnitDays);
    }

    [Fact]
    public async Task Rows_are_by_branch_and_product_and_the_totals_cover_every_page()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var all = await UtilisationAsync(admin, Week);
        var first = await UtilisationAsync(admin, $"{Week}&pageSize=1");

        Assert.Equal(
            ["AKL01 EXC-17", "AKL01 LDR-10", "HAM01 EXC-17", "SYD01 EXC-17"],
            all.Rows.Items.Select(r => $"{r.BranchCode} {r.Sku}"));
        Assert.Equal((1, 4, all.Totals), (first.Rows.Items.Count, first.Rows.Total, first.Totals));
        Assert.Equal(2 + 1 + 1 + 1, all.Totals.Units);
    }

    [Fact]
    public async Task A_region_manager_reads_their_own_region_and_not_another_regions_branch()
    {
        using var north = await SignedInClientAsync(TestData.NorthManagerEmail);
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);

        var own = await UtilisationAsync(north, Week);
        var sydney = await UtilisationAsync(australia, Week);
        var refused = await GetReportAsync(australia, "utilisation", AucklandQuery);

        Assert.DoesNotContain(own.Rows.Items, r => r.BranchCode == "SYD01");
        Assert.All(sydney.Rows.Items, r => Assert.Equal("SYD01", r.BranchCode));
        await AssertProblem(refused, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Theory]
    [InlineData("to=2027-03-07", "from")]
    [InlineData("from=2027-03-01", "to")]
    [InlineData("from=2027-03-07&to=2027-03-01", "to")]
    [InlineData("from=2027-01-01&to=2028-01-02", "to")]
    public async Task A_period_that_is_missing_backwards_or_over_a_year_is_a_validation_error(string query, string field)
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var response = await GetReportAsync(admin, "utilisation", query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_366_day_period_is_allowed()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        Assert.Equal(HttpStatusCode.OK, (await GetReportAsync(admin, "utilisation", "from=2027-01-01&to=2028-01-01")).StatusCode);
    }

    private async Task ChangeStatusAsync(string tag, AssetStatus from, AssetStatus to, DateTimeOffset at)
    {
        var admin = await Api.QueryAsync(db => db.Users.SingleAsync(u => u.Email == TestData.AdminEmail, Ct));
        var unit = await Api.QueryAsync(db => db.Set<Asset>().SingleAsync(a => a.AssetTag == tag, Ct));
        await Api.SaveAsync(new AssetStatusChange { AssetId = unit.Id, FromStatus = from, ToStatus = to, Reason = "Test", At = at, By = admin.Id });
        await Api.QueryAsync(async db =>
        {
            await db.Set<Asset>().Where(a => a.Id == unit.Id).ExecuteUpdateAsync(set => set.SetProperty(a => a.Status, to), Ct);
            return 0;
        });
    }
}

using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Catalogue;

/// <summary>
/// The design's M20 repairs: a unit is under repair exactly while it has an open repair, a repair
/// is opened by check-in or by hand and closed as repaired or retired, and every write is checked
/// against the unit's branch.
/// </summary>
public sealed class RepairTests(ApiFactory api) : OrderTestBase(api)
{
    private static readonly TimeSpan ToPickup = TimeSpan.FromHours(10);
    private static readonly TimeSpan ToReturn = TimeSpan.FromHours(57);

    private static Task<HttpResponseMessage> OpenAsync(HttpClient client, Asset unit, string description = "Hydraulic leak") =>
        SendAsync(client, HttpMethod.Post, $"/api/assets/{unit.Id}/repairs", new { description });

    private static Task<HttpResponseMessage> CloseAsync(HttpClient client, RepairResponse repair, object? body = null, string? ifMatch = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/repairs/{repair.Id}/close", body ?? new { outcome = RepairOutcome.Repaired }, ifMatch ?? $"\"{repair.Version}\"");

    private static async Task<RepairResponse> OpenedAsync(HttpClient client, Asset unit, string description = "Hydraulic leak") =>
        await (await OpenAsync(client, unit, description)).ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);

    private Task<List<Repair>> RepairsAsync() => Api.QueryAsync(db => db.Set<Repair>().AsNoTracking().OrderBy(r => r.Id).ToListAsync(Ct));

    private Task<AssetStatus> StatusAsync(Asset unit) =>
        Api.QueryAsync(db => db.Set<Asset>().Where(a => a.Id == unit.Id).Select(a => a.Status).SingleAsync(Ct));

    private Task<List<AssetStatusChange>> ChangesAsync() =>
        Api.QueryAsync(db => db.Set<AssetStatusChange>().AsNoTracking().OrderBy(c => c.Id).ToListAsync(Ct));

    [Fact]
    public async Task Checking_in_a_damaged_unit_opens_exactly_one_repair_for_its_order()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var thursday = await LaterAsync(ToReturn);
        var unit = onRent.Lines.Single().Assets.Single();

        var order = await (await SendAsync(
            thursday,
            HttpMethod.Post,
            $"/api/orders/{onRent.Id}/check-in",
            new { units = new[] { new { assetId = unit.AssetId, condition = ReturnCondition.Damaged, note = " Bent bucket teeth " } } },
            IfMatch(onRent))).ReadOkJsonAsync<OrderResponse>();

        var repair = Assert.Single(await RepairsAsync());
        Assert.Equal(
            (unit.AssetId, (int?)order.Id, $"Returned damaged on {order.Number}: Bent bucket teeth", RepairStatus.Open, null, null),
            (repair.AssetId, repair.OrderId, repair.Description, repair.Status, repair.Outcome, repair.Cost));
        var listed = await GetAsync<List<RepairResponse>>(thursday, $"/api/orders/{order.Id}/repairs");
        Assert.Equal([(repair.Id, unit.AssetTag)], listed.Select(r => (r.Id, r.AssetTag)));
        Assert.Equal(AssetStatus.UnderRepair, await Api.QueryAsync(db => db.Set<Asset>().Where(a => a.Id == unit.AssetId).Select(a => a.Status).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Opening_a_repair_by_hand_puts_the_unit_under_repair_and_records_the_change()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        using var response = await OpenAsync(staff, AucklandMinis[0], " Hydraulic leak ");

        var repair = await response.ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);
        Assert.Equal($"\"{repair.Version}\"", response.Headers.ETag?.ToString());
        Assert.Equal(
            ("EXC-0001", "Hydraulic leak", RepairStatus.Open, null, 0, World.Auckland.Id, null),
            (repair.AssetTag, repair.Description, repair.Status, repair.Outcome, repair.DaysOpen, repair.BranchId, repair.OrderId));
        Assert.Equal(AssetStatus.UnderRepair, await StatusAsync(AucklandMinis[0]));
        var change = Assert.Single(await ChangesAsync());
        Assert.Equal(
            (AucklandMinis[0].Id, AssetStatus.InService, AssetStatus.UnderRepair, "Hydraulic leak"),
            (change.AssetId, change.FromStatus, change.ToStatus, change.Reason));
    }

    [Fact]
    public async Task A_damaged_check_in_starts_the_repair_already_booked_for_the_unit()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var thursday = await LaterAsync(ToReturn);
        var assetId = onRent.Lines.Single().Assets.Single().AssetId;
        var unit = AucklandMinis.Single(a => a.Id == assetId);
        _ = await (await ScheduleAsync(thursday, unit, "2027-03-20T08:00")).ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);

        _ = await (await SendAsync(
            thursday, HttpMethod.Post, $"/api/orders/{onRent.Id}/check-in",
            new { units = new[] { new { assetId, condition = ReturnCondition.Damaged, note = "Bent teeth" } } },
            IfMatch(onRent))).ReadOkJsonAsync<OrderResponse>();

        var repair = Assert.Single(await RepairsAsync());
        Assert.Equal((RepairStatus.Open, (int?)onRent.Id), (repair.Status, repair.OrderId));
        Assert.Contains("Annual refit", repair.Description, StringComparison.Ordinal);
        Assert.Equal(BookingStatus.Released, Assert.Single(await BlocksAsync()).Status);
    }

    [Fact]
    public async Task A_second_repair_cannot_be_opened_and_a_unit_that_is_retired_or_on_rent_cannot_be_sent_for_repair()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await OpenedAsync(staff, AucklandMinis[0]);
        await SetStatusAsync(AucklandLoader, AssetStatus.Retired);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(lines: (Mini.Id, 1))));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        var rented = AucklandMinis.Single(a => a.AssetTag == Tags(onRent).Single());
        Assert.Equal("EXC-0002", rented.AssetTag);

        await AssertProblem(await OpenAsync(tuesday, AucklandMinis[0]), HttpStatusCode.Conflict, "INVALID_TRANSITION");
        await AssertProblem(await OpenAsync(tuesday, AucklandLoader), HttpStatusCode.Conflict, "INVALID_TRANSITION");
        await AssertProblem(await OpenAsync(tuesday, rented), HttpStatusCode.Conflict, "CONFLICT");
        Assert.Single(await RepairsAsync());
    }

    [Fact]
    public async Task Two_requests_to_open_a_repair_at_once_open_one()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);

        var responses = await Task.WhenAll(OpenAsync(staff, AucklandMinis[0], "One"), OpenAsync(manager, AucklandMinis[0], "Two"));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Conflict],
            responses.Select(r => r.StatusCode).Order());
        var repair = Assert.Single(await RepairsAsync());
        Assert.Equal(RepairStatus.Open, repair.Status);
        Assert.Single(await ChangesAsync());
    }

    [Fact]
    public async Task The_description_is_required_and_at_most_five_hundred_characters()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        await AssertFieldError(await OpenAsync(staff, AucklandMinis[0], "  "), "description");
        await AssertFieldError(await OpenAsync(staff, AucklandMinis[0], new string('r', 501)), "description");
        Assert.Equal(HttpStatusCode.Created, (await OpenAsync(staff, AucklandMinis[0], new string('r', 500))).StatusCode);
        Assert.Equal(200, (await ChangesAsync()).Single().Reason.Length);
    }

    [Fact]
    public async Task Closing_as_repaired_puts_the_unit_back_with_its_cost_and_a_status_change()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var repair = await OpenedAsync(staff, AucklandMinis[0]);
        Api.Time.Advance(TimeSpan.FromDays(3));
        using var later = await SignedInClientAsync(TestData.AucklandStaffEmail);

        using var response = await CloseAsync(later, repair, new { outcome = RepairOutcome.Repaired, cost = 125.5m, note = " New seal " });

        var closed = await response.ReadOkJsonAsync<RepairResponse>();
        Assert.Equal(
            (RepairStatus.Closed, RepairOutcome.Repaired, 125.5m, "New seal", 3, "akl.staff"),
            (closed.Status, closed.Outcome, closed.Cost, closed.ClosingNote, closed.DaysOpen, closed.ClosedByName));
        Assert.Equal(AssetStatus.InService, await StatusAsync(AucklandMinis[0]));
        Assert.Equal(
            [(AssetStatus.InService, AssetStatus.UnderRepair), (AssetStatus.UnderRepair, AssetStatus.InService)],
            (await ChangesAsync()).Select(c => (c.FromStatus, c.ToStatus)));
        Assert.Equal("New seal", (await ChangesAsync())[1].Reason);
        var again = await OpenedAsync(later, AucklandMinis[0], "Leaks again");
        Assert.NotEqual(repair.Id, again.Id);
    }

    private const string NextWeek = "2027-03-09T08:00";

    private static Task<HttpResponseMessage> ScheduleAsync(HttpClient client, Asset unit, string startAt = NextWeek, int days = 2) =>
        SendAsync(client, HttpMethod.Post, $"/api/assets/{unit.Id}/repairs/scheduled", new { description = "Annual refit", startAt, days });

    private static Task<HttpResponseMessage> ActAsync(HttpClient client, RepairResponse repair, string action) =>
        SendAsync(client, HttpMethod.Post, $"/api/repairs/{repair.Id}/{action}", null, $"\"{repair.Version}\"");

    private Task<List<Booking>> BlocksAsync() =>
        Api.QueryAsync(db => db.Set<Booking>().AsNoTracking().Where(b => b.Purpose == BookingPurpose.Repair).ToListAsync(Ct));

    [Fact]
    public async Task A_booked_repair_holds_its_days_and_leaves_the_unit_in_service_until_it_is_started()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var unit = AucklandMinis[0];

        var booked = await (await ScheduleAsync(staff, unit)).ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);
        var statusWhileBooked = await StatusAsync(unit);
        var blockWhileBooked = Assert.Single(await BlocksAsync()).Status;
        var second = await ScheduleAsync(staff, unit, "2027-03-20T08:00");
        var byHand = await OpenAsync(staff, unit);
        var started = await (await ActAsync(staff, booked, "start")).ReadOkJsonAsync<RepairResponse>();
        var again = await ActAsync(staff, started, "start");

        Assert.Equal((RepairStatus.Scheduled, 2, 0), (booked.Status, booked.ScheduledDays, booked.DaysOpen));
        Assert.Equal((AssetStatus.InService, BookingStatus.Active), (statusWhileBooked, blockWhileBooked));
        await AssertProblem(second, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        await AssertProblem(byHand, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Equal(RepairStatus.Open, started.Status);
        Assert.Equal(AssetStatus.UnderRepair, await StatusAsync(unit));
        Assert.Equal(BookingStatus.Released, Assert.Single(await BlocksAsync()).Status);
        await AssertProblem(again, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Fact]
    public async Task A_booked_repair_can_be_cancelled_which_frees_its_days_and_its_block_cannot_be_released_by_itself()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var unit = AucklandMinis[0];
        var booked = await (await ScheduleAsync(staff, unit)).ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);

        var released = await SendAsync(manager, HttpMethod.Delete, $"/api/availability/maintenance/{Assert.Single(await BlocksAsync()).GroupId}");
        var cancelled = await (await ActAsync(staff, booked, "cancel")).ReadOkJsonAsync<RepairResponse>();
        var rebooked = await ScheduleAsync(staff, unit);

        await AssertProblem(released, HttpStatusCode.Conflict, "CONFLICT");
        Assert.Equal(RepairStatus.Cancelled, cancelled.Status);
        Assert.Equal(HttpStatusCode.Created, rebooked.StatusCode);
        Assert.Equal(AssetStatus.InService, await StatusAsync(unit));
    }

    [Fact]
    public async Task A_repair_is_booked_only_in_the_future_and_only_by_those_at_the_branch()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var other = await SignedInClientAsync(TestData.AustraliaManagerEmail);
        var unit = AucklandMinis[0];

        await AssertFieldError(await ScheduleAsync(staff, unit, "2027-02-01T08:00"), "startAt");
        await AssertFieldError(await ScheduleAsync(staff, unit, days: 0), "days");
        Assert.Equal(HttpStatusCode.NotFound, (await ScheduleAsync(other, unit)).StatusCode);
        var booked = await (await ScheduleAsync(staff, unit)).ReadOkJsonAsync<RepairResponse>(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await ActAsync(other, booked, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ActAsync(other, booked, "cancel")).StatusCode);
    }

    [Fact]
    public async Task A_cost_can_be_given_as_parts_and_labour_and_is_their_sum()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var unit = AucklandMinis[0];
        var repair = await OpenedAsync(staff, unit);
        var named = await (await SendAsync(
                staff, HttpMethod.Put, $"/api/repairs/{repair.Id}",
                new { description = repair.Description, repairer = " Coast Hydraulics ", repairerReference = "CH-118" }, $"\"{repair.Version}\""))
            .ReadOkJsonAsync<RepairResponse>();
        var lines = new object[]
        {
            new { kind = "Part", description = "Seal kit", quantity = 2m, unitCost = 45.50m },
            new { kind = "Labour", description = "Fitting", quantity = 1.25m, unitCost = 90.10m },
        };

        var both = await CloseAsync(staff, named, new { outcome = "Repaired", cost = 1m, lines });
        var bad = await CloseAsync(staff, named, new { outcome = "Repaired", lines = new[] { new { kind = "Part", description = " ", quantity = 0m, unitCost = 1m } } });
        var closed = await (await CloseAsync(staff, named, new { outcome = "Repaired", lines })).ReadOkJsonAsync<RepairResponse>();

        Assert.Equal(("Coast Hydraulics", "CH-118"), (named.Repairer, named.RepairerReference));
        await AssertFieldError(both, "cost");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal((203.63m, 2, "Coast Hydraulics"), (closed.Cost, closed.Lines.Count, closed.Repairer));
        Assert.Equal((RepairLineKind.Labour, 112.63m), (closed.Lines[1].Kind, closed.Lines[1].Amount));
    }

    [Fact]
    public async Task Retiring_needs_a_region_manager_or_an_admin_and_retires_the_unit()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var repair = await OpenedAsync(staff, AucklandMinis[0]);

        var refused = await CloseAsync(staff, repair, new { outcome = RepairOutcome.Retired });
        var retired = await (await CloseAsync(manager, repair, new { outcome = RepairOutcome.Retired, note = "Frame cracked" })).ReadOkJsonAsync<RepairResponse>();

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal((RepairStatus.Closed, RepairOutcome.Retired), (retired.Status, retired.Outcome));
        Assert.Equal(AssetStatus.Retired, await StatusAsync(AucklandMinis[0]));
    }

    [Fact]
    public async Task A_repair_closes_once_needs_the_current_version_and_a_cost_within_bounds()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var repair = await OpenedAsync(staff, AucklandMinis[0]);

        await AssertFieldError(await CloseAsync(staff, repair, new { outcome = RepairOutcome.Repaired, cost = -1m }), "cost");
        await AssertFieldError(await CloseAsync(staff, repair, new { outcome = RepairOutcome.Repaired, cost = 1_000_000.01m }), "cost");
        await AssertFieldError(await CloseAsync(staff, repair, new { outcome = RepairOutcome.Repaired, cost = 1.005m }), "cost");
        await AssertFieldError(await CloseAsync(staff, repair, new { outcome = RepairOutcome.Repaired, note = new string('n', 501) }), "note");
        await AssertProblem(
            await SendAsync(staff, HttpMethod.Post, $"/api/repairs/{repair.Id}/close", new { outcome = RepairOutcome.Repaired }),
            (HttpStatusCode)428,
            "VERSION_REQUIRED");
        await AssertProblem(await CloseAsync(staff, repair, ifMatch: "\"AAAAAAAAB9E=\""), HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(staff, repair, new { outcome = RepairOutcome.Repaired, cost = 1_000_000m })).StatusCode);

        var current = await GetAsync<RepairResponse>(staff, $"/api/repairs/{repair.Id}");
        await AssertProblem(await CloseAsync(staff, current), HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Equal(2, (await ChangesAsync()).Count);
    }

    [Fact]
    public async Task The_description_of_an_open_repair_can_be_corrected_but_not_a_closed_one()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var repair = await OpenedAsync(staff, AucklandMinis[0]);

        var updated = await (await SendAsync(staff, HttpMethod.Put, $"/api/repairs/{repair.Id}", new { description = " Cracked hose " }, $"\"{repair.Version}\""))
            .ReadOkJsonAsync<RepairResponse>();
        var closed = await (await CloseAsync(staff, updated)).ReadOkJsonAsync<RepairResponse>();

        Assert.Equal("Cracked hose", updated.Description);
        await AssertProblem(
            await SendAsync(staff, HttpMethod.Put, $"/api/repairs/{repair.Id}", new { description = "Too late" }, $"\"{closed.Version}\""),
            HttpStatusCode.Conflict,
            "INVALID_TRANSITION");
        await AssertFieldError(await SendAsync(staff, HttpMethod.Put, $"/api/repairs/{repair.Id}", new { description = "" }, $"\"{closed.Version}\""), "description");
    }

    [Fact]
    public async Task The_branchs_repairs_are_listed_open_ones_oldest_first_and_closed_ones_newest_first_for_the_branch_only()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var first = await OpenedAsync(staff, AucklandMinis[0], "First");
        Api.Time.Advance(TimeSpan.FromHours(1));
        var second = await OpenedAsync(staff, AucklandMinis[1], "Second");
        var hamilton = await Api.QueryAsync(db => db.Set<Asset>().AsNoTracking().FirstAsync(a => a.BranchId == World.Hamilton.Id, Ct));
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        await OpenedAsync(manager, hamilton, "Elsewhere");
        await CloseAsync(staff, first);
        Api.Time.Advance(TimeSpan.FromHours(1));
        await CloseAsync(staff, second);
        var third = await OpenedAsync(staff, AucklandMinis[0], "Third");

        var open = await GetAsync<PagedResult<RepairResponse>>(staff, $"/api/branches/{World.Auckland.Id}/repairs");
        var closed = await GetAsync<PagedResult<RepairResponse>>(staff, $"/api/branches/{World.Auckland.Id}/repairs?status=Closed&pageSize=1");

        Assert.Equal([third.Id], open.Items.Select(r => r.Id));
        Assert.Equal([second.Id], closed.Items.Select(r => r.Id));
        Assert.Equal((2, 1), (closed.Total, closed.PageSize));
        var history = await GetAsync<List<RepairResponse>>(staff, $"/api/assets/{AucklandMinis[0].Id}/repairs");
        Assert.Equal([third.Id, first.Id], history.Select(r => r.Id));
    }

    [Fact]
    public async Task Every_repair_endpoint_is_checked_against_the_units_branch()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var repair = await OpenedAsync(staff, AucklandMinis[0]);
        await Api.CreateUserAsync("ham.staff@example.test", RentalMimic.Api.Infrastructure.Security.UserRole.Staff, homeBranchId: World.Hamilton.Id);
        using var hamiltonStaff = await SignedInClientAsync("ham.staff@example.test");
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);
        using var north = await SignedInClientAsync(TestData.NorthManagerEmail);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        using var anonymous = Api.CreateClient();
        var branchUrl = $"/api/branches/{World.Auckland.Id}/repairs";
        var assetUrl = $"/api/assets/{AucklandMinis[1].Id}/repairs";
        var repairUrl = $"/api/repairs/{repair.Id}";
        var etag = $"\"{repair.Version}\"";

        foreach (var outsider in new[] { hamiltonStaff, australia })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(new Uri(branchUrl, UriKind.Relative), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(new Uri($"/api/assets/{AucklandMinis[0].Id}/repairs", UriKind.Relative), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(new Uri(repairUrl, UriKind.Relative), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(outsider, AucklandMinis[1])).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(outsider, HttpMethod.Put, repairUrl, new { description = "x" }, etag)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await CloseAsync(outsider, repair)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await OpenAsync(anonymous, AucklandMinis[1])).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(new Uri(branchUrl, UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(admin, HttpMethod.Post, "/api/assets/999999/repairs", new { description = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(new Uri("/api/repairs/999999", UriKind.Relative), Ct)).StatusCode);
        foreach (var insider in new[] { staff, north, admin })
        {
            Assert.Equal(HttpStatusCode.OK, (await insider.GetAsync(new Uri(branchUrl, UriKind.Relative), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await insider.GetAsync(new Uri(assetUrl, UriKind.Relative), Ct)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Created, (await OpenAsync(north, AucklandMinis[1])).StatusCode);
    }

    [Fact]
    public async Task The_orders_repairs_are_for_anyone_who_may_see_the_order()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var order = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);

        Assert.Empty(await GetAsync<List<RepairResponse>>(staff, $"/api/orders/{order.Id}/repairs"));
        Assert.Equal(HttpStatusCode.NotFound, (await australia.GetAsync(new Uri($"/api/orders/{order.Id}/repairs", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task The_migration_opens_a_repair_for_each_unit_already_under_repair_with_its_latest_reason()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var repair = await OpenedAsync(staff, AucklandMinis[0], "Hydraulic leak");
        var bare = await Api.CreateAssetAsync(Mini, World.Auckland, "EXC-0301", AssetStatus.UnderRepair);

        var rebuilt = await Api.QueryAsync(async db =>
        {
            var migrations = db.GetService<IMigrationsAssembly>().Migrations.Keys.Order().ToList();
            var before = migrations[migrations.IndexOf(migrations.Single(m => m.EndsWith("_Repairs", StringComparison.Ordinal))) - 1];
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(before, Ct);
            await migrator.MigrateAsync(null, Ct);
            return await db.Set<Repair>().AsNoTracking().OrderBy(r => r.AssetId).ToListAsync(Ct);
        });

        Assert.Equal(
            [(AucklandMinis[0].Id, "Hydraulic leak", RepairStatus.Open), (bare.Id, "Under repair", RepairStatus.Open)],
            rebuilt.Select(r => (r.AssetId, r.Description, r.Status)));
        Assert.Equal(repair.OpenedAt, rebuilt[0].OpenedAt);
    }
}

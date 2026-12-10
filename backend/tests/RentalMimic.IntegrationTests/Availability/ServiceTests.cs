using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary>
/// The design's M19 service schedule: a unit is due an interval after its last finished service
/// (or after it was acquired), the due list is the branch's, most overdue first, and a service is
/// booked as a maintenance block that blocks the unit like any other.
/// </summary>
public sealed class ServiceTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Wednesday8 = "2027-03-03T08:00";
    private const string Wednesday17 = "2027-03-03T17:00";

    private Task<int> SetIntervalAsync(Product product, int? days) =>
        Api.QueryAsync(db => db.Set<Product>().Where(p => p.Id == product.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ServiceIntervalDays, days), Ct));

    private Task<List<ServiceDueItem>> DueAsync(HttpClient client, string query = "") =>
        GetAsync<List<ServiceDueItem>>(client, $"/api/branches/{World.Auckland.Id}/service-due{query}");

    private static Task<HttpResponseMessage> BookAsync(HttpClient client, Asset unit, string start = Wednesday8, string end = Wednesday17, string? note = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/assets/{unit.Id}/service", new { startAt = start, endAt = end, note });

    [Fact]
    public async Task The_branchs_units_with_a_schedule_are_listed_most_overdue_first_with_their_days_overdue()
    {
        await SetIntervalAsync(Mini, 180);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var due = await DueAsync(staff);

        Assert.Equal(["EXC-0001", "EXC-0002"], due.Select(d => d.AssetTag));
        var first = due[0];
        Assert.Equal(
            (new DateOnly(2026, 6, 1), new DateOnly(2026, 11, 28), 93, CatalogueRules.DefaultServiceMinutes, null, null),
            (first.LastService, first.DueOn, first.DaysOverdue, first.ServiceMinutes, first.ScheduledAt, first.Unavailable));
        Assert.Equal((Mini.Id, "1.7 t mini excavator"), (first.ProductId, first.ProductName));
    }

    [Fact]
    public async Task A_unit_not_yet_due_is_listed_only_when_it_falls_inside_the_days_asked()
    {
        await SetIntervalAsync(Mini, 300);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        Assert.Empty(await DueAsync(staff));
        Assert.Empty(await DueAsync(staff, "?within=14"));
        var soon = await DueAsync(staff, "?within=30");

        Assert.Equal([-27, -27], soon.Select(d => d.DaysOverdue));
        Assert.Equal(new DateOnly(2027, 3, 28), soon[0].DueOn);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("61")]
    public async Task Days_ahead_outside_zero_to_sixty_is_a_field_error(string within)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        await AssertFieldError(await staff.GetAsync(new Uri($"/api/branches/{World.Auckland.Id}/service-due?within={within}", UriKind.Relative), Ct), "within");
    }

    [Fact]
    public async Task A_service_blocks_the_unit_and_once_it_has_finished_the_unit_is_not_due()
    {
        await SetIntervalAsync(Mini, 180);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);

        var booked = await (await BookAsync(manager, AucklandMinis[0])).ReadOkJsonAsync<MaintenanceResponse>(HttpStatusCode.Created);

        Assert.Equal(("Scheduled service", World.Auckland.Id), (booked.Note, booked.BranchId));
        var block = Assert.Single(await BookingsAsync());
        Assert.Equal((BookingKind.Maintenance, BookingPurpose.Service, AucklandMinis[0].Id), (block.Kind, block.Purpose, block.AssetId));
        var scheduled = (await DueAsync(manager)).Single(d => d.AssetTag == "EXC-0001");
        Assert.Equal(booked.StartAt, scheduled.ScheduledAt);

        using var after = await LaterAsync(TimeSpan.FromHours(60), TestData.NorthManagerEmail);
        var remaining = await DueAsync(after);
        Assert.Equal(["EXC-0002"], remaining.Select(d => d.AssetTag));
        var later = await DueAsync(after, "?within=60");
        Assert.Equal(["EXC-0002"], later.Select(d => d.AssetTag));
    }

    [Fact]
    public async Task A_plain_maintenance_block_does_not_count_as_a_service()
    {
        await SetIntervalAsync(Mini, 180);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        using var response = await SendAsync(
            manager,
            HttpMethod.Post,
            "/api/availability/maintenance",
            new { assetIds = new[] { AucklandMinis[0].Id }, startAt = Wednesday8, endAt = Wednesday17, note = "Clean" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var after = await LaterAsync(TimeSpan.FromHours(60), TestData.NorthManagerEmail);

        Assert.Equal(["EXC-0001", "EXC-0002"], (await DueAsync(after)).Select(d => d.AssetTag));
    }

    [Fact]
    public async Task A_service_released_before_it_ended_does_not_count()
    {
        await SetIntervalAsync(Mini, 180);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var booked = await (await BookAsync(manager, AucklandMinis[0])).ReadOkJsonAsync<MaintenanceResponse>(HttpStatusCode.Created);
        using var release = await SendAsync(manager, HttpMethod.Delete, $"/api/availability/maintenance/{booked.GroupId}");
        Assert.Equal(HttpStatusCode.NoContent, release.StatusCode);

        using var after = await LaterAsync(TimeSpan.FromHours(60), TestData.NorthManagerEmail);

        Assert.Equal(["EXC-0001", "EXC-0002"], (await DueAsync(after)).Select(d => d.AssetTag));
    }

    [Fact]
    public async Task A_unit_under_repair_or_on_rent_is_listed_with_the_reason_and_cannot_be_booked()
    {
        await SetIntervalAsync(Mini, 180);
        await SetStatusAsync(AucklandMinis[1], AssetStatus.UnderRepair);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        using var tuesday = await LaterAsync(TimeSpan.FromHours(10), TestData.AucklandStaffEmail);
        var onRent = await CheckedOutAsync(tuesday, reserved);

        var due = await DueAsync(tuesday);

        Assert.Equal(["EXC-0001"], Tags(onRent));
        Assert.Equal(ServiceBlock.UnderRepair, due.Single(d => d.AssetTag == "EXC-0002").Unavailable);
        Assert.Equal(ServiceBlock.OnRent, due.Single(d => d.AssetTag == "EXC-0001").Unavailable);
        await AssertFieldError(await BookAsync(manager, AucklandMinis[1]), "assetId");
        await AssertProblem(await BookAsync(manager, AucklandMinis[0]), HttpStatusCode.Conflict, "CONFLICT");
    }

    [Fact]
    public async Task Booking_a_service_over_an_order_is_refused_with_the_conflict()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));
        var unit = AucklandMinis.Single(a => a.AssetTag == Tags(reserved).Single());

        var response = await BookAsync(manager, unit, Tomorrow8, "2027-03-02T12:00");

        await AssertProblem(response, HttpStatusCode.Conflict, "CONFLICT");
        Assert.DoesNotContain(await BookingsAsync(), b => b.Kind == BookingKind.Maintenance);
    }

    [Fact]
    public async Task Only_an_admin_or_the_branchs_region_manager_books_and_the_due_list_is_the_branchs_to_read()
    {
        await SetIntervalAsync(Mini, 180);
        var unit = AucklandMinis[0];
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);
        using var anonymous = Api.CreateClient();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        Assert.Equal(HttpStatusCode.Forbidden, (await BookAsync(staff, unit)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await BookAsync(australia, unit)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await BookAsync(anonymous, unit)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(admin, HttpMethod.Post, $"/api/assets/{unit.Id + 1000}/service", new { startAt = Wednesday8, endAt = Wednesday17 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await BookAsync(admin, unit)).StatusCode);

        var url = new Uri($"/api/branches/{World.Auckland.Id}/service-due", UriKind.Relative);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await australia.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_service_needs_a_period_that_ends_after_it_starts_and_a_note_not_too_long()
    {
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);

        await AssertFieldError(await BookAsync(manager, AucklandMinis[0], Wednesday17, Wednesday8), "endAt");
        await AssertFieldError(await BookAsync(manager, AucklandMinis[0], note: new string('n', 201)), "note");
    }
}

using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Branches;

public sealed class ScheduleTests(ApiFactory api) : ApiTest(api)
{
    private static readonly TimeOnly Seven = new(7, 0), Eight = new(8, 0), Noon = new(12, 0), Five = new(17, 0);

    [Fact]
    public async Task A_new_branch_has_no_opening_hours()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var week = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/branches/{world.Auckland.Id}/opening-hours")).ReadOkJsonAsync<WeekHours>();

        Assert.Empty(week.Days);
    }

    [Fact]
    public async Task Replacing_the_week_sets_the_listed_days_and_closes_the_rest()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.NorthManagerEmail);
        var url = $"/api/branches/{world.Auckland.Id}/opening-hours";

        var first = await (await client.SendJsonAsync(HttpMethod.Put, url, StandardWeek())).ReadOkJsonAsync<WeekHours>();
        var changed = new WeekHours([new DayHours(DayOfWeek.Monday, Eight, Five), new DayHours(DayOfWeek.Sunday, Eight, Noon)]);
        var second = await (await client.SendJsonAsync(HttpMethod.Put, url, changed)).ReadOkJsonAsync<WeekHours>();
        var read = await (await client.SendJsonAsync(HttpMethod.Get, url)).ReadOkJsonAsync<WeekHours>();

        Assert.Equal(
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday],
            first.Days.Select(d => d.DayOfWeek));
        Assert.Equal(changed.Days, second.Days);
        Assert.Equal(changed.Days, read.Days);
    }

    [Theory]
    [InlineData("07:00:00", "07:00:00", "days[0].closesAt")]
    [InlineData("17:00:00", "07:00:00", "days[0].closesAt")]
    [InlineData("07:00:30", "17:00:00", "days[0].opensAt")]
    [InlineData("07:00:00", "17:00:00.5", "days[0].closesAt")]
    public async Task Hours_must_open_before_they_close_in_whole_minutes(string opensAt, string closesAt, string field)
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/branches/{world.Auckland.Id}/opening-hours",
            new { days = new[] { new { dayOfWeek = "Monday", opensAt, closesAt } } });

        await AssertFieldError(response, field);
    }

    [Fact]
    public async Task A_day_listed_twice_is_a_field_error()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/branches/{world.Auckland.Id}/opening-hours",
            new WeekHours([new DayHours(DayOfWeek.Monday, Seven, Noon), new DayHours(DayOfWeek.Monday, Noon, Five)]));

        await AssertFieldError(response, "days");
    }

    [Fact]
    public async Task Closures_are_added_listed_by_date_and_removed()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.NorthManagerEmail);
        var url = $"/api/branches/{world.Auckland.Id}/closures";

        var anzac = await (await client.SendJsonAsync(HttpMethod.Post, url, new ClosureRequest(new DateOnly(2027, 4, 26), " Anzac Day (observed) ")))
            .ReadOkJsonAsync<ClosureResponse>(HttpStatusCode.Created);
        await (await client.SendJsonAsync(HttpMethod.Post, url, new ClosureRequest(new DateOnly(2027, 3, 26), "Good Friday")))
            .ReadOkJsonAsync<ClosureResponse>(HttpStatusCode.Created);
        var all = await (await client.SendJsonAsync(HttpMethod.Get, url)).ReadOkJsonAsync<List<ClosureResponse>>();
        var april = await (await client.SendJsonAsync(HttpMethod.Get, url + "?from=2027-04-01&to=2027-04-30")).ReadOkJsonAsync<List<ClosureResponse>>();
        var removed = await client.SendJsonAsync(HttpMethod.Delete, $"{url}/{anzac.Id}");
        var left = await (await client.SendJsonAsync(HttpMethod.Get, url)).ReadOkJsonAsync<List<ClosureResponse>>();

        Assert.Equal("Anzac Day (observed)", anzac.Reason);
        Assert.Equal(["Good Friday", "Anzac Day (observed)"], all.Select(c => c.Reason));
        Assert.Equal([anzac], april);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(["Good Friday"], left.Select(c => c.Reason));
    }

    [Fact]
    public async Task A_second_closure_on_the_same_date_is_a_field_error()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/branches/{world.Auckland.Id}/closures";
        await client.SendJsonAsync(HttpMethod.Post, url, new ClosureRequest(new DateOnly(2027, 4, 26), "Anzac Day"));

        var response = await client.SendJsonAsync(HttpMethod.Post, url, new ClosureRequest(new DateOnly(2027, 4, 26), "Again"));

        await AssertFieldError(response, "date");
    }

    [Fact]
    public async Task A_closure_needs_a_reason()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Post, $"/api/branches/{world.Auckland.Id}/closures", new ClosureRequest(new DateOnly(2027, 4, 26), " "));

        await AssertFieldError(response, "reason");
    }

    [Fact]
    public async Task A_closure_cannot_be_removed_through_another_branch()
    {
        var world = await Api.CreateWorldAsync();
        var closure = new BranchClosure { BranchId = world.Hamilton.Id, Date = new DateOnly(2027, 4, 26), Reason = "Anzac Day" };
        await Api.SaveAsync(closure);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Delete, $"/api/branches/{world.Auckland.Id}/closures/{closure.Id}");

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.True(await Api.QueryAsync(db => db.Set<BranchClosure>().AnyAsync(c => c.Id == closure.Id, Ct)));
    }

    [Fact]
    public async Task A_region_closure_closes_every_branch_in_the_region_except_those_already_closed()
    {
        var world = await Api.CreateWorldAsync();
        var date = new DateOnly(2027, 6, 7);
        await Api.SaveAsync(new BranchClosure { BranchId = world.Hamilton.Id, Date = date, Reason = "Stocktake" });
        using var client = await SignedInClientAsync(TestData.NorthManagerEmail);

        var result = await (await client.SendJsonAsync(
            HttpMethod.Post, $"/api/regions/{world.North.Id}/closures", new ClosureRequest(date, "King's Birthday")))
            .ReadOkJsonAsync<RegionClosureResponse>();

        Assert.Equal([(world.Auckland.Id, date, "King's Birthday")], result.Added.Select(c => (c.BranchId, c.Date, c.Reason)));
        Assert.Equal([world.Hamilton.Id], result.SkippedBranchIds);
        var reasons = await Api.QueryAsync(db => db.Set<BranchClosure>()
            .Where(c => c.Date == date)
            .OrderBy(c => c.BranchId)
            .Select(c => new { c.BranchId, c.Reason })
            .ToListAsync(Ct));
        Assert.Equal(
            [(world.Auckland.Id, "King's Birthday"), (world.Hamilton.Id, "Stocktake")],
            reasons.Select(r => (r.BranchId, r.Reason)));
    }

    [Fact]
    public async Task The_calendar_shows_hours_weekends_and_closures()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        await client.SendJsonAsync(HttpMethod.Put, $"/api/branches/{world.Auckland.Id}/opening-hours", StandardWeek());
        await client.SendJsonAsync(
            HttpMethod.Post, $"/api/branches/{world.Auckland.Id}/closures", new ClosureRequest(new DateOnly(2027, 3, 3), "Staff training"));

        // 1 March 2027 is a Monday.
        var days = await (await client.SendJsonAsync(
            HttpMethod.Get, $"/api/branches/{world.Auckland.Id}/calendar?from=2027-03-01&to=2027-03-08"))
            .ReadOkJsonAsync<List<CalendarDay>>();

        Assert.Equal(
            [
                new CalendarDay(new DateOnly(2027, 3, 1), true, Seven, Five, null),
                new CalendarDay(new DateOnly(2027, 3, 2), true, Seven, Five, null),
                new CalendarDay(new DateOnly(2027, 3, 3), false, null, null, "Staff training"),
                new CalendarDay(new DateOnly(2027, 3, 4), true, Seven, Five, null),
                new CalendarDay(new DateOnly(2027, 3, 5), true, Seven, Five, null),
                new CalendarDay(new DateOnly(2027, 3, 6), true, Eight, Noon, null),
                new CalendarDay(new DateOnly(2027, 3, 7), false, null, null, null),
                new CalendarDay(new DateOnly(2027, 3, 8), true, Seven, Five, null),
            ],
            days);
    }

    [Theory]
    [InlineData("from=2027-03-02&to=2027-03-01", HttpStatusCode.BadRequest)]
    [InlineData("from=2027-01-01&to=2028-01-02", HttpStatusCode.BadRequest)]
    [InlineData("from=2027-01-01&to=2028-01-01", HttpStatusCode.OK)]
    [InlineData("from=2027-03-01&to=2027-03-01", HttpStatusCode.OK)]
    public async Task The_calendar_covers_one_day_to_a_year(string query, HttpStatusCode expected)
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/branches/{world.Auckland.Id}/calendar?{query}");

        if (expected == HttpStatusCode.OK)
        {
            Assert.NotEmpty(await response.ReadOkJsonAsync<List<CalendarDay>>());
        }
        else
        {
            await AssertFieldError(response, "to");
        }
    }

    [Fact]
    public async Task The_calendar_needs_both_dates_and_an_existing_branch()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var noTo = await client.SendJsonAsync(HttpMethod.Get, $"/api/branches/{world.Auckland.Id}/calendar?from=2027-03-01");
        var badDate = await client.SendJsonAsync(HttpMethod.Get, $"/api/branches/{world.Auckland.Id}/calendar?from=2027-02-30&to=2027-03-01");
        var noBranch = await client.SendJsonAsync(HttpMethod.Get, $"/api/branches/{world.Sydney.Id + 1000}/calendar?from=2027-03-01&to=2027-03-02");

        await AssertProblem(noTo, HttpStatusCode.BadRequest, "BAD_REQUEST");
        await AssertProblem(badDate, HttpStatusCode.BadRequest, "BAD_REQUEST");
        await AssertProblem(noBranch, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Schedules_of_a_branch_that_does_not_exist_are_404()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var missing = $"/api/branches/{world.Sydney.Id + 1000}";

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, missing + "/opening-hours"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(await client.SendJsonAsync(HttpMethod.Put, missing + "/opening-hours", StandardWeek()), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, missing + "/closures"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(
            await client.SendJsonAsync(HttpMethod.Post, missing + "/closures", new ClosureRequest(new DateOnly(2027, 4, 26), "Anzac Day")),
            HttpStatusCode.NotFound,
            "NOT_FOUND");
        await AssertProblem(
            await client.SendJsonAsync(HttpMethod.Post, $"/api/regions/{world.North.Id + 1000}/closures", new ClosureRequest(new DateOnly(2027, 4, 26), "Anzac Day")),
            HttpStatusCode.NotFound,
            "NOT_FOUND");
    }

    /// <summary>Monday to Friday 7 to 5, Saturday 8 to 12, closed on Sunday.</summary>
    internal static WeekHours StandardWeek() => new(
    [
        new DayHours(DayOfWeek.Monday, Seven, Five),
        new DayHours(DayOfWeek.Tuesday, Seven, Five),
        new DayHours(DayOfWeek.Wednesday, Seven, Five),
        new DayHours(DayOfWeek.Thursday, Seven, Five),
        new DayHours(DayOfWeek.Friday, Seven, Five),
        new DayHours(DayOfWeek.Saturday, Eight, Noon),
    ]);
}

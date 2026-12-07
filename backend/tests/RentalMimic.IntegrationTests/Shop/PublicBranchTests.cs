using System.Net;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>The design's M11 public branches: the active ones, and one branch's hours and closures.</summary>
public sealed class PublicBranchTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task The_list_holds_the_active_branches_by_region_then_name()
    {
        await BranchesAsync();
        using var client = CreateClient();

        var branches = await (await client.SendJsonAsync(HttpMethod.Get, "/api/public/branches"))
            .ReadOkJsonAsync<List<PublicBranchSummary>>();

        Assert.Equal(
            [("Australia", "Sydney", "sydney"), ("North", "Auckland", "auckland"), ("North", "Hamilton", "hamilton")],
            branches.Select(b => (b.Region, b.Name, b.Slug)));
        var auckland = branches[1];
        Assert.Equal(("1 Test Street", "Auckland", "1010", "09 000 0000"), (auckland.AddressLine, auckland.City, auckland.Postcode, auckland.Phone));
    }

    [Fact]
    public async Task A_branch_has_its_weekly_hours_from_Monday()
    {
        await BranchesAsync();
        using var client = CreateClient();

        var auckland = await GetAsync(client, "auckland");

        Assert.Equal(
            [
                DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday,
            ],
            auckland.OpeningHours.Select(h => h.DayOfWeek));
        Assert.Equal(new PublicOpeningHours(DayOfWeek.Monday, new(7, 0), new(17, 0)), auckland.OpeningHours[0]);
        Assert.Equal(new PublicOpeningHours(DayOfWeek.Saturday, new(8, 0), new(12, 0)), auckland.OpeningHours[5]);
        Assert.Empty((await GetAsync(client, "hamilton")).OpeningHours);
    }

    [Fact]
    public async Task Closures_run_for_eight_weeks_from_today_at_the_branch()
    {
        var world = await BranchesAsync();
        foreach (var branch in new[] { world.Auckland, world.Sydney })
        {
            await Api.CloseAsync(branch, new DateOnly(2027, 2, 28), "Yesterday");
            await Api.CloseAsync(branch, new DateOnly(2027, 3, 1), "First of March");
            await Api.CloseAsync(branch, new DateOnly(2027, 3, 2), "Second of March");
            await Api.CloseAsync(branch, new DateOnly(2027, 4, 25), "Anzac Day");
            await Api.CloseAsync(branch, new DateOnly(2027, 4, 26), "Anzac Day observed");
            await Api.CloseAsync(branch, new DateOnly(2027, 4, 27), "Too far ahead");
        }

        // 12:00 UTC on 1 March: already 2 March in Auckland, still 1 March in Sydney.
        Api.Time.SetUtcNow(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero));
        using var client = CreateClient();

        Assert.Equal(
            ["2027-03-02 Second of March", "2027-04-25 Anzac Day", "2027-04-26 Anzac Day observed"],
            (await GetAsync(client, "auckland")).Closures.Select(Describe));
        Assert.Equal(
            ["2027-03-01 First of March", "2027-03-02 Second of March", "2027-04-25 Anzac Day"],
            (await GetAsync(client, "sydney")).Closures.Select(Describe));
    }

    [Theory]
    [InlineData("whangarei")]
    [InlineData("no-such-branch")]
    public async Task An_inactive_or_unknown_branch_is_not_found(string slug)
    {
        await BranchesAsync();
        using var client = CreateClient();

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, $"/api/public/branches/{slug}"), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Public_branch_responses_carry_only_the_fields_a_visitor_may_see()
    {
        var world = await BranchesAsync();
        await Api.CloseAsync(world.Auckland, new DateOnly(2027, 3, 3), "Stocktake");
        using var client = CreateClient();

        Assert.Equal(
            ["[].addressLine", "[].city", "[].name", "[].phone", "[].postcode", "[].region", "[].slug"],
            await client.FieldsAsync("/api/public/branches"));
        Assert.Equal(
            [
                "addressLine", "city", "closures", "closures[].date", "closures[].reason", "name",
                "openingHours", "openingHours[].closesAt", "openingHours[].dayOfWeek", "openingHours[].opensAt",
                "phone", "postcode", "region", "slug",
            ],
            await client.FieldsAsync("/api/public/branches/auckland"));
    }

    /// <summary>The test world's branches, Auckland with weekday and Saturday hours, and an inactive Whangārei.</summary>
    private async Task<World> BranchesAsync()
    {
        var world = await Api.CreateWorldAsync();
        await Api.OpenAsync(world.Auckland);
        await Api.CreateBranchAsync(world.North, "WRE01", "Whangarei", isActive: false);
        return world;
    }

    private static async Task<PublicBranch> GetAsync(HttpClient client, string slug) =>
        await (await client.SendJsonAsync(HttpMethod.Get, $"/api/public/branches/{slug}")).ReadOkJsonAsync<PublicBranch>();

    private static string Describe(PublicClosure closure) => $"{closure.Date:yyyy-MM-dd} {closure.Reason}";
}

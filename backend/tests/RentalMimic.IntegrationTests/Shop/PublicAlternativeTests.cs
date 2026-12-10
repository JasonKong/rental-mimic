using System.Net;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M18 alternatives: when a choice is not free, the same dates at other branches and the
/// same branch a few days either side, nearest first, each agreeing with M13's answer for it.
/// </summary>
public sealed class PublicAlternativeTests(ApiFactory api) : OrderTestBase(api)
{
    private string Query(string branch = "auckland", int quantity = 1, string from = Tomorrow8, string to = Thursday17) =>
        $"/api/public/availability/alternatives?branch={branch}&product={Mini.Slug}&quantity={quantity}&from={from}&to={to}";

    private async Task BookAucklandOutAsync()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await (await staff.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Mini.Id, quantity = 2, startAt = Tomorrow8, endAt = Thursday17 }))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);
    }

    private static string Local(DateTimeOffset instant) => instant.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_branch_that_is_booked_out_is_offered_other_branches_then_later_days_each_as_M13_answers()
    {
        await BookAucklandOutAsync();
        using var client = CreateClient();

        var alternatives = await GetAsync<List<PublicAlternative>>(client, Query());

        // Other branches on the same dates first (by name), then the nearest free days at Auckland:
        // the days before are past, those up to Friday overlap the hold or end on a closed Sunday.
        Assert.Equal(
            [("hamilton", 0), ("sydney", 0), ("auckland", 4), ("auckland", 6), ("auckland", 7)],
            alternatives.Select(a => (a.Branch, a.ShiftDays)));
        foreach (var alternative in alternatives)
        {
            var single = await GetAsync<PublicAvailability>(
                client,
                $"/api/public/availability?branch={alternative.Branch}&product={Mini.Slug}&quantity=1&from={Local(alternative.From)}&to={Local(alternative.To)}");
            Assert.Equal((single.Band, single.Price), (alternative.Band, alternative.Price));
            Assert.NotEqual(PublicAvailabilityBand.None, alternative.Band);
        }

        Assert.Equal(Currency.AUD, alternatives.Single(a => a.Branch == "sydney").Price!.Currency);
        Assert.All(alternatives.Where(a => a.ShiftDays != 0), a => Assert.Equal(Thursday17.Length, Local(a.To).Length));
    }

    [Fact]
    public async Task A_moved_period_keeps_the_length_of_the_choice()
    {
        await BookAucklandOutAsync();
        using var client = CreateClient();

        var alternatives = await GetAsync<List<PublicAlternative>>(client, Query());

        var moved = alternatives.First(a => a.ShiftDays == 6);
        Assert.Equal(new DateTimeOffset(2027, 3, 8, 8, 0, 0, TimeSpan.FromHours(13)), moved.From);
        Assert.Equal(new DateTimeOffset(2027, 3, 10, 17, 0, 0, TimeSpan.FromHours(13)), moved.To);
    }

    [Fact]
    public async Task Nothing_is_offered_when_the_quantity_is_free_nowhere()
    {
        using var client = CreateClient();

        var alternatives = await GetAsync<List<PublicAlternative>>(client, Query(quantity: 3));

        Assert.Empty(alternatives);
    }

    [Fact]
    public async Task A_free_choice_still_gets_the_nearest_options_and_the_answer_is_never_cached()
    {
        using var client = CreateClient();

        var response = await client.GetAsync(new Uri(Query(), UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.InRange((await response.ReadOkJsonAsync<List<PublicAlternative>>()).Count, 1, AlternativeFinder.MaxOffered);
    }

    [Theory]
    [InlineData("no-such-branch", 1, "2027-03-02T08:00", "2027-03-04T17:00", "branch")]
    [InlineData("auckland", 0, "2027-03-02T08:00", "2027-03-04T17:00", "quantity")]
    [InlineData("auckland", 1, "2027-03-01T08:00", "2027-03-04T17:00", "from")]
    [InlineData("auckland", 1, "2027-03-07T08:00", "2027-03-08T17:00", "from")]
    [InlineData("auckland", 1, "2027-03-02T08:00", "2027-03-02T07:00", "to")]
    public async Task A_choice_that_breaks_the_rules_is_a_field_error_as_for_M13(string branch, int quantity, string from, string to, string field)
    {
        using var client = CreateClient();

        var response = await client.GetAsync(new Uri(Query(branch, quantity, from, to), UriKind.Relative), Ct);

        await AssertFieldError(response, field);
    }

    [Fact]
    public async Task The_answer_carries_only_what_a_visitor_may_see()
    {
        using var client = CreateClient();

        var fields = await client.FieldsAsync(Query());

        Assert.Equal(
            ["[].band", "[].branch", "[].branchName", "[].from", "[].price", "[].shiftDays", "[].to"],
            fields.Where(f => f.Count(c => c == '.') == 1).ToList());
    }
}

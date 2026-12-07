using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary>The M3 rules, through <c>POST /api/availability/holds</c> and <c>DELETE /api/availability/holds/{groupId}</c>.</summary>
public sealed class HoldTests(ApiFactory api) : HoldTestBase(api)
{
    [Fact]
    public async Task Rule_7_and_8_a_hold_takes_units_that_fit_alike_in_tag_order_for_15_minutes()
    {
        var product = await ProductAsync();
        var third = await AssetAsync(product, "EXC-0003");
        var first = await AssetAsync(product, "EXC-0001");
        var second = await AssetAsync(product, "EXC-0002");
        using var client = await ClientForAsync(Actor.Staff);

        var response = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, quantity: 2));

        var hold = await response.ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);
        Assert.Null(response.Headers.Location);
        Assert.Equal([(first.Id, "EXC-0001"), (second.Id, "EXC-0002")], hold.Assets.Select(a => (a.AssetId, a.AssetTag)));
        Assert.Equal(
            (DateTimeOffset.Parse("2027-03-02T08:00+13:00"), DateTimeOffset.Parse("2027-03-02T17:00+13:00")),
            (hold.StartAt, hold.EndAt));
        Assert.Equal(DateTimeOffset.Parse("2027-03-02T18:00+13:00"), hold.BlockedUntil);
        Assert.Equal(ApiFactory.StartTime.AddMinutes(15), hold.ExpiresAt);

        var bookings = await BookingsAsync();
        Assert.Equal([first.Id, second.Id], bookings.Select(b => b.AssetId).Order());
        Assert.All(bookings, b =>
        {
            Assert.Equal((hold.GroupId, BookingKind.Hold, BookingStatus.Active), (b.GroupId, b.Kind, b.Status));
            Assert.Equal(World.AucklandStaff.Id, b.CreatedBy);
        });
        Assert.DoesNotContain(bookings, b => b.AssetId == third.Id);
    }

    [Fact]
    public async Task Times_in_the_response_carry_the_branch_offset_at_each_instant()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);

        // New Zealand daylight saving ends on Sunday 4 April 2027.
        var response = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, "2027-04-02T08:00", "2027-04-05T08:00"));

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("2027-04-02T08:00:00+13:00", json.RootElement.GetProperty("startAt").GetString());
        Assert.Equal("2027-04-05T08:00:00+12:00", json.RootElement.GetProperty("endAt").GetString());
        Assert.Equal("2027-03-01T22:15:00+13:00", json.RootElement.GetProperty("expiresAt").GetString());
    }

    [Fact]
    public async Task Sydney_holds_are_in_Sydney_time()
    {
        await Api.OpenAsync(World.Sydney);
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001", World.Sydney);
        using var client = await ClientForAsync(Actor.Admin);

        var response = await PostHoldAsync(client, Hold(World.Sydney.Id, product.Id));

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("2027-03-02T08:00:00+11:00", json.RootElement.GetProperty("startAt").GetString());
    }

    [Fact]
    public async Task Rule_4_only_units_in_service_at_the_branch_without_a_live_booking_are_allocated()
    {
        var product = await ProductAsync();
        var held = await AssetAsync(product, "EXC-0001");
        var free = await AssetAsync(product, "EXC-0002");
        await AssetAsync(product, "EXC-0003", status: AssetStatus.UnderRepair);
        await AssetAsync(product, "EXC-0004", status: AssetStatus.Retired);
        await AssetAsync(product, "EXC-0005", World.Hamilton);
        using var client = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));

        var tooMany = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, quantity: 2));
        var one = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));

        await AssertProblem(tooMany, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        Assert.Equal(1, await FreeAsync(tooMany));
        var hold = await one.ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);
        Assert.Equal(free.Id, Assert.Single(hold.Assets).AssetId);
        Assert.Equal([held.Id, free.Id], (await BookingsAsync()).Select(b => b.AssetId));
    }

    [Fact]
    public async Task Rule_2_a_unit_stays_blocked_for_its_turnaround_after_a_booking_ends()
    {
        var product = await ProductAsync(turnaroundMinutes: 60);
        await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, Tomorrow8, "2027-03-02T12:00"));

        var duringTurnaround = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, "2027-03-02T12:59", Tomorrow17));
        var before = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, "2027-03-02T07:00", "2027-03-02T07:59"));
        var after = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, "2027-03-02T13:00", Tomorrow17));

        await AssertProblem(duringTurnaround, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        Assert.Equal(0, await FreeAsync(duringTurnaround));

        // 07:59 plus the hour of turnaround runs into the hold at 08:00.
        await AssertProblem(before, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        Assert.Equal(HttpStatusCode.Created, after.StatusCode);
    }

    [Fact]
    public async Task Rule_1_periods_are_half_open_so_back_to_back_bookings_do_not_overlap()
    {
        var product = await ProductAsync(turnaroundMinutes: 0);
        await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, Tomorrow8, "2027-03-02T12:00"));

        var overlapping = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, "2027-03-02T11:59", Tomorrow17));
        var touching = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, "2027-03-02T12:00", Tomorrow17));

        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        Assert.Equal(HttpStatusCode.Created, touching.StatusCode);
    }

    [Fact]
    public async Task Rule_3_an_expired_hold_stops_counting_at_once()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));

        Api.Time.Advance(HoldRules.Lifetime - TimeSpan.FromSeconds(1));
        var stillHeld = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));
        Api.Time.Advance(TimeSpan.FromSeconds(1));
        var expired = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));

        Assert.Equal(HttpStatusCode.Conflict, stillHeld.StatusCode);
        Assert.Equal(HttpStatusCode.Created, expired.StatusCode);
        Assert.Equal([BookingStatus.Active, BookingStatus.Active], (await BookingsAsync()).Select(b => b.Status));
    }

    [Fact]
    public async Task Rule_3_the_expiry_job_marks_expired_holds_released()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        await AssetAsync(product, "EXC-0002");
        using var client = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));
        Api.Time.Advance(TimeSpan.FromMinutes(10));
        await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));
        Api.Time.Advance(TimeSpan.FromMinutes(5));

        var released = await ReleaseExpiredAsync();
        var again = await ReleaseExpiredAsync();

        Assert.Equal((1, 0), (released, again));
        var bookings = await BookingsAsync();
        Assert.Equal([BookingStatus.Released, BookingStatus.Active], bookings.Select(b => b.Status));
        Assert.Equal(Api.Time.GetUtcNow(), bookings[0].UpdatedAt);
    }

    [Fact]
    public async Task Rule_8_releasing_a_hold_frees_its_units_at_once()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);
        var hold = await (await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id)))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);

        var release = await client.DeleteAsync($"/api/availability/holds/{hold.GroupId}", Ct);
        var releaseAgain = await client.DeleteAsync($"/api/availability/holds/{hold.GroupId}", Ct);
        var next = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (release.StatusCode, releaseAgain.StatusCode));
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        var released = (await BookingsAsync())[0];
        Assert.Equal((BookingStatus.Released, World.AucklandStaff.Id), (released.Status, released.UpdatedBy));
    }

    [Fact]
    public async Task Releasing_a_hold_that_does_not_exist_is_not_found()
    {
        using var client = await ClientForAsync(Actor.Staff);

        var response = await client.DeleteAsync($"/api/availability/holds/{Guid.CreateVersion7()}", Ct);

        await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    public static TheoryData<string, string, string, string> OutsideOpeningHours() => new()
    {
        // Start, end, the field in error, its message.
        { "2027-03-07T08:00", "2027-03-08T08:00", "startAt", "The branch is closed on Sun 7 Mar 2027." },
        { Tomorrow8, "2027-03-07T10:00", "endAt", "The branch is closed on Sun 7 Mar 2027." },
        { "2027-03-03T08:00", "2027-03-04T08:00", "startAt", "The branch is closed on Wed 3 Mar 2027 (Stocktake)." },
        { "2027-03-02T06:59", Tomorrow17, "startAt", "The branch is open from 07:00 to 17:00 on Tue 2 Mar 2027." },
        { Tomorrow17, "2027-03-04T08:00", "startAt", "The branch is open from 07:00 to 17:00 on Tue 2 Mar 2027." },
        { Tomorrow8, "2027-03-02T17:01", "endAt", "The branch is open from 07:00 to 17:00 on Tue 2 Mar 2027." },
        { "2027-03-06T08:00", "2027-03-06T12:01", "endAt", "The branch is open from 08:00 to 12:00 on Sat 6 Mar 2027." },
    };

    [Theory]
    [MemberData(nameof(OutsideOpeningHours))]
    public async Task Rule_5_a_hold_starts_and_ends_while_the_branch_is_open(string start, string end, string field, string message)
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        await Api.CloseAsync(World.Auckland, new DateOnly(2027, 3, 3), "Stocktake");
        using var client = await ClientForAsync(Actor.Staff);

        var response = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, start, end));

        Assert.Equal(message, await FieldErrorAsync(response, field));
    }

    [Theory]
    [InlineData("2027-03-02T07:00", "2027-03-02T17:00")]
    [InlineData("2027-03-02T16:59", "2027-03-04T07:00")]
    [InlineData("2027-03-05T16:00", "2027-03-08T07:00")]
    public async Task Rule_5_the_days_between_may_be_closed_and_the_end_may_be_at_closing(string start, string end)
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        await Api.CloseAsync(World.Auckland, new DateOnly(2027, 3, 3), "Stocktake");
        using var client = await ClientForAsync(Actor.Staff);

        var response = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, start, end));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public static TheoryData<string, string, string, string> BadTimes() => new()
    {
        { "2027-03-02T08:00:00+13:00", Tomorrow17, "startAt", HoldRules.LocalTimeMessage },
        { Tomorrow8, "2027-03-02T04:00:00Z", "endAt", HoldRules.LocalTimeMessage },
        { "2027-03-02T08:00:30", Tomorrow17, "startAt", HoldRules.LocalTimeMessage },
        { "2027-09-26T02:30", "2027-09-27T08:00", "startAt", "This time does not exist at the branch: the clocks go forward then." },
        { "2027-03-01T21:00", Tomorrow17, "startAt", "Choose a start that is not in the past." },
        { "2028-03-02T08:00", "2028-03-02T12:00", "startAt", "Choose a start within 365 days." },
        { Tomorrow8, Tomorrow8, "endAt", "End after the start." },
        { Tomorrow8, "2028-03-02T08:00", "endAt", "Cover at most 365 days." },
    };

    [Theory]
    [MemberData(nameof(BadTimes))]
    public async Task Rule_6_times_are_branch_local_whole_minutes_that_exist_and_lie_ahead(
        string start, string end, string field, string message)
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);

        var response = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, start, end));

        Assert.Equal(message, await FieldErrorAsync(response, field));
    }

    [Fact]
    public async Task The_branch_product_and_quantity_are_checked()
    {
        var product = await ProductAsync();
        var retired = await ProductAsync("EXC-27", isActive: false);
        await AssetAsync(product, "EXC-0001");
        var closedBranch = await Api.CreateBranchAsync(World.North, "WHG01", "Whangarei", isActive: false);
        using var client = await ClientForAsync(Actor.Admin);

        var cases = new (object Hold, string Field, string Message)[]
        {
            (Hold(World.Auckland.Id, product.Id, quantity: 0), "quantity", "Hold 1 to 20 units."),
            (Hold(World.Auckland.Id, product.Id, quantity: 21), "quantity", "Hold 1 to 20 units."),
            (Hold(0, product.Id), "branchId", "Choose a branch."),
            (Hold(999_999, product.Id), "branchId", "Choose a branch."),
            (Hold(closedBranch.Id, product.Id), "branchId", "This branch is no longer active."),
            (Hold(World.Auckland.Id, 999_999), "productId", "Choose a product."),
            (Hold(World.Auckland.Id, retired.Id), "productId", "This product is no longer offered."),
        };

        foreach (var (hold, field, message) in cases)
        {
            Assert.Equal(message, await FieldErrorAsync(await PostHoldAsync(client, hold), field));
        }

        Assert.Empty(await BookingsAsync());
    }

    [Fact]
    public async Task A_repeated_hold_with_the_same_key_returns_the_same_hold()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        await AssetAsync(product, "EXC-0002");
        using var client = await ClientForAsync(Actor.Staff);

        var first = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id), "hold-1");
        var repeat = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id), "hold-1");

        Assert.Equal(HttpStatusCode.Created, repeat.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await repeat.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["true"], repeat.Headers.GetValues(IdempotencyKeys.ReplayedHeaderName));
        Assert.Single(await BookingsAsync());
    }

    [Fact]
    public async Task The_same_key_for_a_different_hold_is_refused()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        await AssetAsync(product, "EXC-0002");
        using var client = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id), "hold-1");

        var response = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, quantity: 2), "hold-1");

        await AssertProblem(response, HttpStatusCode.UnprocessableEntity, "IDEMPOTENCY_KEY_REUSED");
        Assert.Single(await BookingsAsync());
    }

    [Fact]
    public async Task A_hold_that_fails_validation_does_not_use_up_its_key()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);

        var invalid = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, quantity: 0), "hold-1");
        var valid = await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id), "hold-1");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.Created), (invalid.StatusCode, valid.StatusCode));
    }

    private static readonly (string Endpoint, int[] Expected)[] Writes =
    [
        //                              Admin OwnMgr OtherMgr Staff Anon
        ("POST /holds at Auckland",      [201, 201, 403, 201, 401]),
        ("POST /holds at Hamilton",      [201, 201, 403, 403, 401]),
        ("DELETE /holds at Auckland",    [204, 204, 403, 204, 401]),
    ];

    public static TheoryData<string, Actor, int> WriteCases() => MatrixAssert.Cases(Writes);

    [Theory]
    [MemberData(nameof(WriteCases))]
    public async Task Holds_are_placed_and_released_by_those_who_work_at_the_branch(string endpoint, Actor actor, int expected)
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        await AssetAsync(product, "EXC-0002", World.Hamilton);
        using var admin = await ClientForAsync(Actor.Admin);
        var placed = await (await PostHoldAsync(admin, Hold(World.Auckland.Id, product.Id, "2027-03-03T08:00", "2027-03-03T12:00")))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);
        using var client = await ClientForAsync(actor);

        var response = endpoint switch
        {
            "POST /holds at Auckland" => await PostHoldAsync(client, Hold(World.Auckland.Id, product.Id)),
            "POST /holds at Hamilton" => await PostHoldAsync(client, Hold(World.Hamilton.Id, product.Id)),
            "DELETE /holds at Auckland" => await client.DeleteAsync($"/api/availability/holds/{placed.GroupId}", Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint)),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }

    private async Task<int> ReleaseExpiredAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HoldExpiry>().ReleaseExpiredAsync(Ct);
    }

    private static async Task<int> FreeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("free").GetInt32();
    }

    private static async Task<string?> FieldErrorAsync(HttpResponseMessage response, string field)
    {
        await AssertFieldError(response, field);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString();
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary><c>POST /api/availability/maintenance</c> and <c>DELETE /api/availability/maintenance/{groupId}</c>.</summary>
public sealed class MaintenanceTests(ApiFactory api) : HoldTestBase(api)
{
    private static object Block(int[] assetIds, string startAt = Tomorrow8, string endAt = Tomorrow17, string note = "Annual service") =>
        new { assetIds, startAt, endAt, note };

    private static async Task<HttpResponseMessage> PostBlockAsync(HttpClient client, object block, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/availability/maintenance")
        {
            Content = JsonContent.Create(block, options: TestJson.Options),
        };
        if (key is not null)
        {
            request.Headers.Add(IdempotencyKeys.HeaderName, key);
        }

        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_manager_blocks_chosen_assets_for_any_period_with_a_note()
    {
        var product = await ProductAsync();
        var first = await AssetAsync(product, "EXC-0001");
        var second = await AssetAsync(product, "EXC-0002", status: AssetStatus.UnderRepair);
        await AssetAsync(product, "EXC-0003");
        using var client = await ClientForAsync(Actor.OwnManager);

        // Rule 5 does not apply: Sunday night to early Monday, when the branch is closed.
        var response = await PostBlockAsync(
            client, Block([second.Id, first.Id], "2027-03-07T00:00", "2027-03-08T06:00", "  Annual service "));

        var block = await response.ReadOkJsonAsync<MaintenanceResponse>(HttpStatusCode.Created);
        Assert.Equal(
            [(first.Id, "EXC-0001"), (second.Id, "EXC-0002")],
            block.Assets.Select(a => (a.AssetId, a.AssetTag)));
        Assert.Equal((World.Auckland.Id, "Annual service"), (block.BranchId, block.Note));
        Assert.Equal(
            (DateTimeOffset.Parse("2027-03-07T00:00+13:00"), DateTimeOffset.Parse("2027-03-08T06:00+13:00")),
            (block.StartAt, block.EndAt));
        var bookings = await BookingsAsync();
        Assert.Equal(2, bookings.Count);
        Assert.All(bookings, b =>
        {
            Assert.Equal((block.GroupId, BookingKind.Maintenance, BookingStatus.Active), (b.GroupId, b.Kind, b.Status));
            Assert.Equal((b.EndAt, (DateTimeOffset?)null, "Annual service"), (b.BlockedUntil, b.ExpiresAt, b.Note));
            Assert.Equal(World.NorthManager.Id, b.CreatedBy);
        });
    }

    [Fact]
    public async Task A_blocked_unit_cannot_be_held_while_the_block_lasts()
    {
        var product = await ProductAsync(turnaroundMinutes: 60);
        var asset = await AssetAsync(product, "EXC-0001");
        using var manager = await ClientForAsync(Actor.OwnManager);
        await PostBlockAsync(manager, Block([asset.Id], "2027-03-02T13:00", Tomorrow17));
        using var staff = await ClientForAsync(Actor.Staff);

        var overlapping = await PostHoldAsync(staff, Hold(World.Auckland.Id, product.Id, Tomorrow8, "2027-03-02T12:01"));
        var turnaroundTouching = await PostHoldAsync(staff, Hold(World.Auckland.Id, product.Id, Tomorrow8, "2027-03-02T12:00"));
        var after = await PostHoldAsync(staff, Hold(World.Auckland.Id, product.Id, "2027-03-03T08:00", "2027-03-03T12:00"));

        await AssertProblem(overlapping, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        Assert.Equal(HttpStatusCode.Created, turnaroundTouching.StatusCode);
        Assert.Equal(HttpStatusCode.Created, after.StatusCode);
    }

    [Fact]
    public async Task A_block_that_conflicts_with_a_live_booking_is_refused_and_names_the_assets()
    {
        var product = await ProductAsync(turnaroundMinutes: 60);
        var held = await AssetAsync(product, "EXC-0001");
        var free = await AssetAsync(product, "EXC-0002");
        using var staff = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(staff, Hold(World.Auckland.Id, product.Id, Tomorrow8, "2027-03-02T12:00"));
        using var manager = await ClientForAsync(Actor.OwnManager);

        // The hold blocks its unit until 13:00, after the hour of turnaround.
        var inTurnaround = await PostBlockAsync(manager, Block([held.Id, free.Id], "2027-03-02T12:59", Tomorrow17));
        var afterTurnaround = await PostBlockAsync(manager, Block([held.Id, free.Id], "2027-03-02T13:00", Tomorrow17));

        await AssertProblem(inTurnaround, HttpStatusCode.Conflict, "CONFLICT");
        using var json = JsonDocument.Parse(await inTurnaround.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Booked: EXC-0001.", json.RootElement.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Created, afterTurnaround.StatusCode);
        Assert.Equal(3, (await BookingsAsync()).Count);
    }

    [Fact]
    public async Task An_expired_hold_does_not_stand_in_the_way_of_a_block()
    {
        var product = await ProductAsync();
        var asset = await AssetAsync(product, "EXC-0001");
        using var staff = await ClientForAsync(Actor.Staff);
        await PostHoldAsync(staff, Hold(World.Auckland.Id, product.Id));
        using var manager = await ClientForAsync(Actor.OwnManager);

        var whileHeld = await PostBlockAsync(manager, Block([asset.Id]));
        Api.Time.Advance(HoldRules.Lifetime);
        var afterExpiry = await PostBlockAsync(manager, Block([asset.Id]));

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Created), (whileHeld.StatusCode, afterExpiry.StatusCode));
    }

    [Fact]
    public async Task Releasing_a_block_frees_its_units()
    {
        var product = await ProductAsync();
        var asset = await AssetAsync(product, "EXC-0001");
        using var manager = await ClientForAsync(Actor.OwnManager);
        var block = await (await PostBlockAsync(manager, Block([asset.Id])))
            .ReadOkJsonAsync<MaintenanceResponse>(HttpStatusCode.Created);

        var release = await manager.DeleteAsync($"/api/availability/maintenance/{block.GroupId}", Ct);
        var again = await manager.DeleteAsync($"/api/availability/maintenance/{block.GroupId}", Ct);
        var hold = await PostHoldAsync(manager, Hold(World.Auckland.Id, product.Id));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (release.StatusCode, again.StatusCode));
        Assert.Equal(HttpStatusCode.Created, hold.StatusCode);
        Assert.Equal(
            (BookingStatus.Released, World.NorthManager.Id),
            (await BookingsAsync()).Where(b => b.Kind == BookingKind.Maintenance).Select(b => (b.Status, b.UpdatedBy)).Single());
    }

    [Fact]
    public async Task Only_maintenance_groups_are_released_here()
    {
        var product = await ProductAsync();
        await AssetAsync(product, "EXC-0001");
        using var manager = await ClientForAsync(Actor.OwnManager);
        var hold = await (await PostHoldAsync(manager, Hold(World.Auckland.Id, product.Id)))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);

        var asMaintenance = await manager.DeleteAsync($"/api/availability/maintenance/{hold.GroupId}", Ct);
        var unknown = await manager.DeleteAsync($"/api/availability/maintenance/{Guid.CreateVersion7()}", Ct);

        await AssertProblem(asMaintenance, HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(unknown, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal(BookingStatus.Active, Assert.Single(await BookingsAsync()).Status);
    }

    [Fact]
    public async Task The_assets_times_and_note_are_checked()
    {
        var product = await ProductAsync();
        var auckland = await AssetAsync(product, "EXC-0001");
        var hamilton = await AssetAsync(product, "EXC-0002", World.Hamilton);
        var retired = await AssetAsync(product, "EXC-0003", status: AssetStatus.Retired);
        using var client = await ClientForAsync(Actor.Admin);

        var cases = new (object Block, string Field, string Message)[]
        {
            (Block([]), "assetIds", "Choose 1 to 20 different assets."),
            (Block([.. Enumerable.Range(1, 21)]), "assetIds", "Choose 1 to 20 different assets."),
            (Block([auckland.Id, auckland.Id]), "assetIds", "Choose 1 to 20 different assets."),
            (Block([auckland.Id, 999_999]), "assetIds", "Choose assets that exist."),
            (Block([auckland.Id, hamilton.Id]), "assetIds", "Choose assets of one branch."),
            (Block([auckland.Id, retired.Id]), "assetIds", "Retired assets cannot be blocked: EXC-0003."),
            (Block([auckland.Id], note: " "), "note", "Say what the maintenance is."),
            (Block([auckland.Id], note: new string('n', 201)), "note", "Use at most 200 characters."),
            (Block([auckland.Id], "2027-03-01T21:59"), "startAt", "Choose a start that is not in the past."),
            (Block([auckland.Id], "2027-09-26T02:00", "2027-09-26T08:00"), "startAt", HoldRules.SkippedTimeMessage),
            (Block([auckland.Id], Tomorrow8, Tomorrow8), "endAt", "End after the start."),
            (Block([auckland.Id], "2027-03-02T08:00:00Z"), "startAt", HoldRules.LocalTimeMessage),
        };

        foreach (var (block, field, message) in cases)
        {
            var response = await PostBlockAsync(client, block);
            await AssertFieldError(response, field);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
        }

        Assert.Empty(await BookingsAsync());
    }

    [Fact]
    public async Task A_block_can_start_in_the_current_minute()
    {
        var product = await ProductAsync();
        var asset = await AssetAsync(product, "EXC-0001");
        Api.Time.Advance(TimeSpan.FromSeconds(30));
        using var client = await ClientForAsync(Actor.OwnManager);

        var response = await PostBlockAsync(client, Block([asset.Id], "2027-03-01T22:00", "2027-03-02T07:00"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task A_repeated_block_with_the_same_key_returns_the_same_block()
    {
        var product = await ProductAsync();
        var asset = await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.OwnManager);

        var first = await PostBlockAsync(client, Block([asset.Id]), "block-1");
        var repeat = await PostBlockAsync(client, Block([asset.Id]), "block-1");

        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await repeat.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["true"], repeat.Headers.GetValues(IdempotencyKeys.ReplayedHeaderName));
        Assert.Single(await BookingsAsync());
    }

    private static readonly (string Endpoint, int[] Expected)[] Writes =
    [
        //                                  Admin OwnMgr OtherMgr Staff Anon
        ("POST /maintenance at Auckland",    [201, 201, 403, 403, 401]),
        ("DELETE /maintenance at Auckland",  [204, 204, 403, 403, 401]),
    ];

    public static TheoryData<string, Actor, int> WriteCases() => MatrixAssert.Cases(Writes);

    [Theory]
    [MemberData(nameof(WriteCases))]
    public async Task Admins_and_the_region_manager_block_and_release(string endpoint, Actor actor, int expected)
    {
        var product = await ProductAsync();
        var blocked = await AssetAsync(product, "EXC-0001");
        var free = await AssetAsync(product, "EXC-0002");
        using var admin = await ClientForAsync(Actor.Admin);
        var placed = await (await PostBlockAsync(admin, Block([blocked.Id])))
            .ReadOkJsonAsync<MaintenanceResponse>(HttpStatusCode.Created);
        using var client = await ClientForAsync(actor);

        var response = endpoint switch
        {
            "POST /maintenance at Auckland" => await PostBlockAsync(client, Block([free.Id])),
            "DELETE /maintenance at Auckland" => await client.DeleteAsync($"/api/availability/maintenance/{placed.GroupId}", Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint)),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }
}

using System.Net;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary>
/// Allocation under concurrency: many requests at once never book one unit twice. CI runs this
/// class on its own ten times in a row before M3 is done.
/// </summary>
public sealed class HoldConcurrencyTests(ApiFactory api) : HoldTestBase(api)
{
    [Fact]
    public async Task Of_50_parallel_holds_for_the_last_free_unit_exactly_one_succeeds()
    {
        var product = await ProductAsync();
        var asset = await AssetAsync(product, "EXC-0001");
        using var client = await ClientForAsync(Actor.Staff);

        var responses = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(_ => PostHoldAsync(client, Hold(World.Auckland.Id, product.Id))));

        var statuses = responses.GroupBy(r => r.StatusCode).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<HttpStatusCode, int> { [HttpStatusCode.Created] = 1, [HttpStatusCode.Conflict] = 49 }, statuses);
        var booking = Assert.Single(await BookingsAsync());
        Assert.Equal((asset.Id, BookingStatus.Active), (booking.AssetId, booking.Status));
    }

    [Fact]
    public async Task Parallel_holds_share_out_the_free_units_without_booking_one_twice()
    {
        var product = await ProductAsync();
        for (var i = 1; i <= 5; i++)
        {
            await AssetAsync(product, $"EXC-000{i}");
        }

        using var client = await ClientForAsync(Actor.Staff);

        var responses = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => PostHoldAsync(client, Hold(World.Auckland.Id, product.Id, quantity: 2))));

        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(18, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var bookings = await BookingsAsync();
        Assert.Equal(4, bookings.Count);
        Assert.Equal(4, bookings.Select(b => b.AssetId).Distinct().Count());
    }

    [Fact]
    public async Task A_maintenance_block_and_holds_racing_for_one_unit_never_both_take_it()
    {
        var product = await ProductAsync();
        var asset = await AssetAsync(product, "EXC-0001");
        using var staff = await ClientForAsync(Actor.Staff);
        using var manager = await ClientForAsync(Actor.OwnManager);

        var block = manager.SendJsonAsync(
            HttpMethod.Post,
            "/api/availability/maintenance",
            new { assetIds = new[] { asset.Id }, startAt = Tomorrow8, endAt = Tomorrow17, note = "Annual service" });
        var holds = Enumerable.Range(0, 20).Select(_ => PostHoldAsync(staff, Hold(World.Auckland.Id, product.Id))).ToList();
        var responses = await Task.WhenAll([block, .. holds]);

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Single(await BookingsAsync());
    }

    [Fact]
    public async Task A_transfer_and_holds_racing_for_one_unit_never_both_take_it()
    {
        var product = await ProductAsync();
        var asset = await AssetAsync(product, "EXC-0001");
        using var staff = await ClientForAsync(Actor.Staff);
        using var manager = await ClientForAsync(Actor.OwnManager);

        var transfer = manager.SendJsonAsync(
            HttpMethod.Post,
            "/api/transfers",
            new
            {
                fromBranchId = World.Auckland.Id,
                toBranchId = World.Hamilton.Id,
                dispatchAt = "2027-03-02T09:00",
                arriveAt = "2027-03-03T12:00",
                assetIds = new[] { asset.Id },
            });
        var holds = Enumerable.Range(0, 20).Select(_ => PostHoldAsync(staff, Hold(World.Auckland.Id, product.Id))).ToList();
        var responses = await Task.WhenAll([transfer, .. holds]);

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Single(await BookingsAsync(), b => b.Status == BookingStatus.Active);
    }

    [Fact]
    public async Task Holds_for_two_products_at_the_same_branch_both_succeed()
    {
        var mini = await ProductAsync("EXC-17");
        var midi = await ProductAsync("EXC-55");
        await AssetAsync(mini, "EXC-0001");
        await AssetAsync(midi, "EXC-0002");
        using var client = await ClientForAsync(Actor.Staff);

        var responses = await Task.WhenAll(
            PostHoldAsync(client, Hold(World.Auckland.Id, mini.Id)),
            PostHoldAsync(client, Hold(World.Auckland.Id, midi.Id)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(2, (await BookingsAsync()).Count);
    }
}

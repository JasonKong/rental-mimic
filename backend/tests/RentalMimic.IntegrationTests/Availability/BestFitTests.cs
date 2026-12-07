using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary>
/// Best-fit allocation, the design's M8 change to rule 7 of M3. Each test holds a unit of a product
/// with an hour of turnaround for tomorrow, Tuesday 2 March, from 08:00 to 17:00 (blocked until
/// 18:00); now is Monday 1 March at 22:00 in Auckland. Tag order alone would take EXC-0001 first.
/// </summary>
public sealed class BestFitTests(ApiFactory api) : HoldTestBase(api)
{
    private Product _product = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _product = await ProductAsync(turnaroundMinutes: 60);
    }

    [Fact]
    public async Task Best_fit_a_hold_takes_the_unit_whose_free_stretch_around_the_period_is_shortest()
    {
        var freeForWeeks = await AssetAsync(_product, "EXC-0001");
        var tight = await AssetAsync(_product, "EXC-0002");
        await BookAsync(freeForWeeks, BookingKind.Maintenance, "2027-03-22T08:00", "2027-03-22T17:00");
        await BookAsync(tight, BookingKind.Maintenance, "2027-03-02T06:00", "2027-03-02T07:30");
        await BookAsync(tight, BookingKind.Maintenance, "2027-03-03T07:00", "2027-03-03T12:00");
        using var client = await ClientForAsync(Actor.Staff);

        var first = await HeldAsync(client);
        var second = await HeldAsync(client);

        Assert.Equal([tight.Id, freeForWeeks.Id], [first, second]);
    }

    [Fact]
    public async Task Best_fit_a_stretch_without_end_comes_last_the_shortest_lead_first_counting_only_live_bookings()
    {
        var idle = await AssetAsync(_product, "EXC-0001");
        var justBack = await AssetAsync(_product, "EXC-0002");
        var leaving = await AssetAsync(_product, "EXC-0003");

        // None of EXC-0001's bookings is live now: a block that ended last month counts from now,
        // and a released block and an expired hold that end when the period starts do not count.
        await BookAsync(idle, BookingKind.Maintenance, "2027-02-22T08:00", "2027-02-22T17:00");
        await BookAsync(idle, BookingKind.Maintenance, "2027-03-02T07:00", Tomorrow8, b => b.Status = BookingStatus.Released);
        await BookAsync(idle, BookingKind.Hold, "2027-03-02T07:00", Tomorrow8, b => b.ExpiresAt = Api.Time.GetUtcNow().AddMinutes(-1));
        await BookAsync(justBack, BookingKind.Maintenance, "2027-03-02T06:00", "2027-03-02T07:30");

        // A transfer's booking blocks its unit without end, from the dispatch on.
        await BookAsync(leaving, BookingKind.Transfer, "2027-03-22T09:00", "2027-03-23T12:00");
        using var client = await ClientForAsync(Actor.Staff);

        var held = new[] { await HeldAsync(client), await HeldAsync(client), await HeldAsync(client) };

        Assert.Equal([leaving.Id, justBack.Id, idle.Id], held);
        Assert.Equal(TransferBookings.OpenEnd, (await BookingsAsync()).Single(b => b.Kind == BookingKind.Transfer).BlockedUntil);
    }

    [Fact]
    public async Task Best_fit_comes_after_the_units_the_caller_prefers()
    {
        var idle = await AssetAsync(_product, "EXC-0001");
        var freeForWeeks = await AssetAsync(_product, "EXC-0002");
        var tight = await AssetAsync(_product, "EXC-0003");
        await BookAsync(tight, BookingKind.Maintenance, "2027-03-02T06:00", "2027-03-02T07:30");
        await BookAsync(tight, BookingKind.Maintenance, "2027-03-03T07:00", "2027-03-03T12:00");
        await BookAsync(freeForWeeks, BookingKind.Maintenance, "2027-03-22T08:00", "2027-03-22T17:00");

        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var availability = scope.ServiceProvider.GetRequiredService<IAvailabilityService>();
        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var held = await availability.AllocateAsync(
                new AllocationRequest(World.Auckland.Id, _product.Id, 2, Nz(Tomorrow8), Nz(Tomorrow17)) { Preferred = [idle.Id] },
                BookingKind.Hold,
                Ct);
            await transaction.CommitAsync(Ct);
            return held;
        });

        var allocated = Assert.IsType<AllocationResult.Allocated>(result);
        Assert.Equal([(idle.Id, "EXC-0001"), (tight.Id, "EXC-0003")], allocated.Assets.Select(a => (a.AssetId, a.AssetTag)));
    }

    /// <summary>Holds one unit for the period and returns its asset ID.</summary>
    private async Task<int> HeldAsync(HttpClient client)
    {
        var hold = await (await PostHoldAsync(client, Hold(World.Auckland.Id, _product.Id)))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);
        return Assert.Single(hold.Assets).AssetId;
    }

    /// <summary>
    /// A live booking written straight to the database, at New Zealand daylight time (March): a
    /// maintenance block, a hold for 15 minutes, or a transfer without end; <paramref name="change"/>
    /// may change it before it is saved.
    /// </summary>
    private async Task BookAsync(Asset asset, BookingKind kind, string start, string end, Action<Booking>? change = null)
    {
        var booking = new Booking
        {
            GroupId = Guid.CreateVersion7(),
            AssetId = asset.Id,
            Kind = kind,
            StartAt = Nz(start),
            EndAt = Nz(end),
            BlockedUntil = kind == BookingKind.Transfer ? TransferBookings.OpenEnd : Nz(end),
            Status = BookingStatus.Active,
            ExpiresAt = kind == BookingKind.Hold ? Api.Time.GetUtcNow() + HoldRules.Lifetime : null,
        };
        change?.Invoke(booking);
        await Api.SaveAsync(booking);
    }

    private static DateTimeOffset Nz(string local) => DateTimeOffset.Parse($"{local}+13:00", CultureInfo.InvariantCulture);
}

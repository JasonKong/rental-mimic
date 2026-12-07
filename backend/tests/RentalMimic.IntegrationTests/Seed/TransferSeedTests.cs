using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.Api.Seed;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Seed;

/// <summary>The seeded transfers and partial returns (M8-6). The test clock is Monday 1 March 2027, 22:00 in Auckland.</summary>
public sealed class TransferSeedTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Every_region_with_two_branches_gets_a_transfer_in_each_status_between_its_first_two()
    {
        var result = await SeedAsync();

        var transfers = await Api.QueryAsync(db => (
            from t in db.Set<Transfer>()
            join f in db.Set<Branch>() on t.FromBranchId equals f.Id
            join d in db.Set<Branch>() on t.ToBranchId equals d.Id
            select new { From = f.Code, To = d.Code, t.Status }).ToListAsync(Ct));

        Assert.Equal(12, result.Transfers);
        Assert.Equal(
            [
                .. new[] { ("AKL01", "HLZ01"), ("CHC01", "DUD01"), ("PMR01", "WLG01") }
                    .SelectMany(pair => Enum.GetValues<TransferStatus>().Select(status => (pair.Item1, pair.Item2, status))),
            ],
            transfers.Select(t => (t.From, t.To, t.Status)).Order());
    }

    [Fact]
    public async Task Seeded_transfers_follow_the_APIs_rules()
    {
        await SeedAsync();
        var now = Api.Time.GetUtcNow();
        var transfers = await Api.QueryAsync(db => db.Set<Transfer>().AsNoTracking().Include(t => t.Assets).ToListAsync(Ct));
        var branches = await Api.QueryAsync(db => db.Set<Branch>().ToDictionaryAsync(b => b.Id, Ct));
        var bookings = await Api.QueryAsync(db => db.Set<Booking>().AsNoTracking().ToDictionaryAsync(b => b.Id, Ct));
        var assets = await Api.QueryAsync(db => db.Set<Asset>().AsNoTracking().ToDictionaryAsync(a => a.Id, Ct));
        var users = await Api.QueryAsync(db => db.Users.ToDictionaryAsync(u => u.Id, Ct));
        await using var scope = Api.Services.CreateAsyncScope();
        var calendar = scope.ServiceProvider.GetRequiredService<IBranchCalendar>();

        foreach (var transfer in transfers)
        {
            var (from, to) = (branches[transfer.FromBranchId], branches[transfer.ToBranchId]);
            DateTime Local(DateTimeOffset instant, Branch branch) =>
                TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(branch.TimeZoneId)).DateTime;

            // The dispatch is in the source's opening hours as a start, the arrival in the destination's as an end.
            foreach (var (local, branch, isEnd) in new[] { (Local(transfer.DispatchAt, from), from, false), (Local(transfer.ArriveAt, to), to, true) })
            {
                var day = Assert.Single((await calendar.GetAsync(branch.Id, DateOnly.FromDateTime(local), DateOnly.FromDateTime(local), Ct))!);
                var time = TimeOnly.FromDateTime(local);
                Assert.True(day.IsOpen && time >= day.OpensAt && (isEnd ? time <= day.ClosesAt : time < day.ClosesAt), $"{transfer.Number} out of hours");
            }

            Assert.Equal(
                (DateOnly.FromDateTime(Local(transfer.DispatchAt, from)), DateOnly.FromDateTime(Local(transfer.ArriveAt, to))),
                (transfer.DispatchDate, transfer.ArriveDate));
            Assert.True(transfer.DispatchAt < transfer.ArriveAt);

            // Requested by the region's manager before the dispatch; dispatched by the source's staff, received by the destination's.
            Assert.Equal(from.RegionId, users[transfer.CreatedBy!.Value].RegionId);
            Assert.True(transfer.CreatedAt < transfer.DispatchAt && transfer.CreatedAt < now, $"{transfer.Number} requested late");
            if (transfer.DispatchedBy is { } sender)
            {
                Assert.Equal(from.Id, users[sender].HomeBranchId);
                Assert.True(transfer.DispatchedAt < now);
            }

            if (transfer.ReceivedBy is { } receiver)
            {
                Assert.Equal(to.Id, users[receiver].HomeBranchId);
                Assert.True(transfer.DispatchedAt < transfer.ReceivedAt && transfer.ReceivedAt < now);
            }

            // Each unit is booked from the dispatch until it is received, and is where its transfer left it.
            Assert.InRange(transfer.Assets.Count, 1, 2);
            foreach (var unit in transfer.Assets)
            {
                var booking = bookings[unit.BookingId];
                Assert.Equal((BookingKind.Transfer, unit.AssetId), (booking.Kind, booking.AssetId));
                Assert.Equal(AssetStatus.InService, assets[unit.AssetId].Status);
                var expected = transfer.Status switch
                {
                    TransferStatus.Requested => (BookingStatus.Active, transfer.DispatchAt, TransferBookings.OpenEnd, from.Id),
                    TransferStatus.InTransit => (BookingStatus.Active, Earliest(transfer.DispatchedAt!.Value, transfer.DispatchAt), TransferBookings.OpenEnd, from.Id),
                    TransferStatus.Received => (BookingStatus.Active, Earliest(transfer.DispatchedAt!.Value, transfer.DispatchAt), transfer.ReceivedAt!.Value, to.Id),
                    _ => (BookingStatus.Released, transfer.DispatchAt, TransferBookings.OpenEnd, from.Id),
                };
                Assert.Equal(expected, (booking.Status, booking.StartAt, booking.BlockedUntil, assets[unit.AssetId].BranchId));
            }
        }

        // No unit is booked twice, and nothing books a unit at a branch it has left.
        var live = bookings.Values.Where(b => b.Status == BookingStatus.Active).ToList();
        Assert.DoesNotContain(live, a => live.Any(b => b.Id != a.Id && b.AssetId == a.AssetId && a.StartAt < b.BlockedUntil && b.StartAt < a.BlockedUntil));
        var received = transfers.Where(t => t.Status == TransferStatus.Received).SelectMany(t => t.Assets.Select(a => (a.AssetId, t.ReceivedAt!.Value))).ToList();
        Assert.All(received, unit => Assert.DoesNotContain(live, b => b.AssetId == unit.AssetId && b.Kind != BookingKind.Transfer && b.BlockedUntil > now));

        // Every transfer reads through the API.
        using var admin = await SignedInClientAsync(SeedData.AdminEmail);
        foreach (var transfer in transfers)
        {
            await (await admin.GetAsync(new Uri($"/api/transfers/{transfer.Id}", UriKind.Relative), Ct)).ReadOkJsonAsync<TransferResponse>();
        }
    }

    [Fact]
    public async Task Both_boards_show_their_transfers()
    {
        await SeedAsync();
        var ids = await Api.QueryAsync(db => db.Set<Branch>().Where(b => b.Code == "AKL01" || b.Code == "HLZ01").ToDictionaryAsync(b => b.Code, b => b.Id, Ct));
        using var auckland = await SignedInClientAsync("akl.staff@example.test");
        using var hamilton = await SignedInClientAsync("hlz.staff@example.test");

        var source = await (await auckland.GetAsync(new Uri($"/api/branches/{ids["AKL01"]}/board", UriKind.Relative), Ct)).ReadOkJsonAsync<BranchBoard>();
        var destination = await (await hamilton.GetAsync(new Uri($"/api/branches/{ids["HLZ01"]}/board", UriKind.Relative), Ct)).ReadOkJsonAsync<BranchBoard>();
        var list = await (await auckland.GetAsync(new Uri("/api/transfers", UriKind.Relative), Ct)).ReadOkJsonAsync<PagedResult<TransferSummary>>();

        Assert.Equal(TransferStatus.Requested, Assert.Single(source.TransfersToDispatch).Status);
        Assert.Empty(source.TransfersInTransit);
        var inTransit = Assert.Single(destination.TransfersInTransit);
        Assert.Equal(("AKL01", TransferStatus.InTransit), (inTransit.FromCode, inTransit.Status));
        Assert.Equal(4, list.Total);
    }

    [Fact]
    public async Task Every_branch_has_an_order_on_rent_with_one_of_its_two_units_back()
    {
        await SeedAsync();
        var orders = await Api.QueryAsync(db => db.Set<Order>().AsNoTracking()
            .Include(o => o.Lines).ThenInclude(l => l.Assets).Include(o => o.Events)
            .Where(o => o.Status == OrderStatus.OnRent && o.Lines.Any(l => l.Assets.Any(u => u.ReturnedAt != null)))
            .AsSplitQuery()
            .ToListAsync(Ct));

        Assert.Equal(7, orders.Select(o => o.BranchId).Distinct().Count());
        Assert.Equal(7, orders.Count);
        using var admin = await SignedInClientAsync(SeedData.AdminEmail);
        foreach (var order in orders)
        {
            var units = Assert.Single(order.Lines).Assets;
            Assert.Equal([false, true], units.Select(u => u.ReturnedAt is null).Order());
            Assert.Null(order.ActualReturnAt);
            var checkIn = Assert.Single(order.Events, e => e.Type == OrderEventType.CheckedIn);
            Assert.Equal((OrderStatus.OnRent, OrderStatus.OnRent), (checkIn.FromStatus!.Value, checkIn.ToStatus));

            var response = await (await admin.GetAsync(new Uri($"/api/orders/{order.Id}", UriKind.Relative), Ct)).ReadOkJsonAsync<OrderResponse>();
            var parts = response.Lines.Single().Parts;
            Assert.Equal(2, parts.Count);
            Assert.Equal([false, true], parts.Select(p => p.ReturnedAt is null));
            Assert.Equal([OrderAction.CheckIn], response.AllowedActions);
        }
    }

    /// <summary>A booking starts at the actual dispatch when that is earlier than planned.</summary>
    private static DateTimeOffset Earliest(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private async Task<SeedResult> SeedAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var seeder = ActivatorUtilities.CreateInstance<DevSeeder>(scope.ServiceProvider);
        return await seeder.SeedAsync(TestUsers.Password, Ct);
    }
}

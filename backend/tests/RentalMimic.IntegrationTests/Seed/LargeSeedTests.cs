using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.Api.Seed;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Seed;

/// <summary>
/// The large seed at a small size, on the test database: what it writes must be data the API
/// could have written, above all no unit booked twice.
/// </summary>
public sealed class LargeSeedTests(ApiFactory api) : ApiTest(api)
{
    private static readonly LargeSeedSize Size = new(Assets: 900, Bookings: 2_500);

    [Fact]
    public async Task The_large_seed_grows_the_seed_to_its_size_without_booking_a_unit_twice()
    {
        var (result, _) = await FillAsync();

        Assert.Equal(Size.Assets, result.TotalAssets);
        Assert.Equal(Size.Assets - CatalogueSeedData.Assets.Count, result.Assets);
        Assert.InRange(result.TotalBookings, Size.Bookings * 8 / 10, Size.Bookings * 12 / 10);
        Assert.True(result.MaintenanceBookings > 0 && result.ReleasedHolds > 0);
        Assert.Equal(0, await OverlapsAsync());
    }

    [Fact]
    public async Task Every_closed_large_seed_order_has_an_invoice_numbered_without_gaps_and_a_payment_that_settles_it()
    {
        var (_, lastSeeded) = await FillAsync();

        var closed = await Api.QueryAsync(db => db.Set<Order>().Where(o => o.Id > lastSeeded && o.Status == OrderStatus.Closed).Select(o => new { o.Id, o.Total }).ToListAsync(Ct));
        var invoices = await Api.QueryAsync(db => db.Set<Invoice>().Where(i => i.OrderId > lastSeeded).ToListAsync(Ct));
        var payments = await Api.QueryAsync(db => db.Set<OrderPayment>().Where(p => p.OrderId > lastSeeded).ToListAsync(Ct));
        var counters = await Api.QueryAsync(db => db.Set<InvoiceCounter>().ToListAsync(Ct));
        var all = await Api.QueryAsync(db => db.Set<Invoice>().Select(i => i.Number).ToListAsync(Ct));

        Assert.NotEmpty(closed);
        Assert.Equal(closed.Select(o => o.Id).Order(), invoices.Select(i => i.OrderId).Order());
        Assert.All(invoices, i => Assert.Equal(0m, i.Total - i.DepositApplied - i.PaidAtBranch + i.RefundedAtBranch - i.WrittenOff));
        Assert.Equal(closed.Sum(o => o.Total), payments.Where(p => p.Kind == PaymentKind.Payment).Sum(p => p.Amount));
        // About one invoice in twenty has a credit note (M21); no refund gives back more than one credits.
        var notes = await Api.QueryAsync(db => db.Set<CreditNote>().Where(n => n.OrderId > lastSeeded).ToListAsync(Ct));
        Assert.Equal(invoices.Count / 20, notes.Count);
        var credited = notes.ToDictionary(n => n.OrderId, n => n.Total);
        Assert.All(payments.Where(p => p.Kind == PaymentKind.Refund), p => Assert.Equal(credited[p.OrderId], p.Amount));
        var noteCounters = await Api.QueryAsync(db => db.Set<CreditNoteCounter>().ToListAsync(Ct));
        Assert.Equal(await Api.QueryAsync(db => db.Set<CreditNote>().CountAsync(Ct)), noteCounters.Sum(c => c.Last));
        // Numbers run from 1 in each region with no gap, and the region's counter says where they stop.
        Assert.All(all.GroupBy(n => n[..n.IndexOf('-', StringComparison.Ordinal)]), region =>
            Assert.Equal(Enumerable.Range(1, region.Count()).Select(n => $"{region.Key}-INV-{n:D6}"), region.Order()));
        Assert.Equal(all.Count, counters.Sum(c => c.Last));
        Assert.All(invoices, i => Assert.Contains("\"category\":\"", i.Lines, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_large_seed_order_is_in_the_status_its_dates_give_it_with_its_units_linked()
    {
        var (_, lastSeeded) = await FillAsync();
        var now = Api.Time.GetUtcNow();

        var orders = await Api.QueryAsync(db => db.Set<Order>()
            .Where(o => o.Id > lastSeeded)
            .Select(o => new
            {
                o.Status,
                o.PickupAt,
                o.ReturnAt,
                Quantity = o.Lines.Sum(l => l.Quantity),
                Units = o.Lines.SelectMany(l => l.Assets).Count(),
                Events = o.Events.Count,
            })
            .ToListAsync(Ct));

        Assert.All(orders, o =>
        {
            switch (o.Status)
            {
                case OrderStatus.Quote:
                    Assert.Equal((0, 1), (o.Units, o.Events));
                    Assert.True(o.PickupAt > now);
                    break;
                case OrderStatus.Reserved:
                    Assert.True(o.PickupAt > now);
                    Assert.Equal(o.Quantity, o.Units);
                    break;
                case OrderStatus.OnRent:
                    Assert.True(o.PickupAt <= now);
                    Assert.Equal(o.Quantity, o.Units);
                    break;
                case OrderStatus.Returned or OrderStatus.Closed:
                    Assert.True(o.ReturnAt < now);
                    Assert.Equal(o.Quantity, o.Units);
                    break;
                default:
                    Assert.Equal(OrderStatus.Cancelled, o.Status);
                    break;
            }
        });
        Assert.Equal(
            Enum.GetValues<OrderStatus>().Order(),
            orders.Select(o => o.Status).Distinct().Order());

        // Every order booking belongs to a unit of its line, and a cancelled order's are released.
        var stray = await Api.QueryAsync(db => (
            from b in db.Set<Booking>()
            where b.Kind == BookingKind.Order
            join u in db.Set<OrderLineAsset>() on b.Id equals u.BookingId into units
            from u in units.DefaultIfEmpty()
            where u == null || u.OrderLineId != b.OrderLineId || u.AssetId != b.AssetId
            select b.Id).CountAsync(Ct));
        Assert.Equal(0, stray);

        // Its orders are priced from the branch's list: none is for a customer with a list of its own (M9).
        var ownListCustomers = await Api.QueryAsync(db => db.Set<PriceList>().Where(l => l.CustomerId != null)
            .Select(l => l.CustomerId!.Value).ToListAsync(Ct));
        var priced = await Api.QueryAsync(db => db.Set<Order>()
            .Where(o => o.Id > lastSeeded)
            .Select(o => new { o.CustomerId, o.PriceListId, Lines = o.Lines.Select(l => l.PriceListId).ToList() })
            .ToListAsync(Ct));
        Assert.Equal(2, ownListCustomers.Count);
        Assert.DoesNotContain(priced, o => ownListCustomers.Contains(o.CustomerId));
        Assert.All(priced, o => Assert.All(o.Lines, list => Assert.Equal(o.PriceListId, list)));
    }

    [Fact]
    public async Task Some_assets_arrived_by_a_transfer_before_their_first_booking_and_some_leave_after_their_last()
    {
        var (result, _) = await FillAsync();
        var now = Api.Time.GetUtcNow();
        var units = await Api.QueryAsync(db => (
            from t in db.Set<Transfer>()
            join u in db.Set<TransferAsset>() on t.Id equals u.TransferId
            join b in db.Set<Booking>() on u.BookingId equals b.Id
            join a in db.Set<Asset>() on u.AssetId equals a.Id
            select new
            {
                t.Number, t.Status, t.FromBranchId, t.ToBranchId, t.DispatchAt, t.ReceivedAt,
                a.BranchId, u.AssetId, b.Kind, BookingStatus = b.Status, b.StartAt, b.BlockedUntil, b.Note,
            }).ToListAsync(Ct));
        var others = await Api.QueryAsync(db => db.Set<Booking>()
            .Where(b => b.Status == BookingStatus.Active && b.Kind != BookingKind.Transfer)
            .GroupBy(b => b.AssetId)
            .Select(g => new { AssetId = g.Key, First = g.Min(b => b.StartAt), Last = g.Max(b => b.BlockedUntil) })
            .ToDictionaryAsync(g => g.AssetId, Ct));

        // The development seed's transfers are within days of now; the large seed's before or after its window.
        var arrived = units.Where(u => u.DispatchAt < now.AddDays(-LargeSeeder.DaysBack)).ToList();
        var leaving = units.Where(u => u.DispatchAt > now.AddDays(LargeSeeder.DaysAhead)).ToList();

        Assert.InRange(result.ReceivedTransfers, result.Assets / 40, result.Assets / 10);
        Assert.InRange(result.RequestedTransfers, 0, result.Assets / 25);
        Assert.Equal((result.ReceivedTransfers, result.RequestedTransfers), (arrived.Count, leaving.Count));
        Assert.All(arrived, u =>
        {
            Assert.Equal((TransferStatus.Received, u.ToBranchId, BookingKind.Transfer, BookingStatus.Active), (u.Status, u.BranchId, u.Kind, u.BookingStatus));
            Assert.Equal(u.ReceivedAt, u.BlockedUntil);
            Assert.True(!others.TryGetValue(u.AssetId, out var booked) || booked.First >= u.BlockedUntil, $"{u.Number} arrived after a booking");
            Assert.Equal($"{u.Number} to", u.Note?[..(u.Number.Length + 3)]);
        });
        Assert.All(leaving, u =>
        {
            Assert.Equal((TransferStatus.Requested, u.FromBranchId, BookingStatus.Active), (u.Status, u.BranchId, u.BookingStatus));
            Assert.Equal((u.DispatchAt, TransferBookings.OpenEnd), (u.StartAt, u.BlockedUntil));
            Assert.True(!others.TryGetValue(u.AssetId, out var booked) || booked.Last <= u.StartAt, $"{u.Number} leaves before a booking ends");
        });
    }

    [Fact]
    public void The_command_points_the_application_at_its_own_database_on_the_same_server()
    {
        var configuration = new ConfigurationManager();
        configuration["ConnectionStrings:RentalMimic"] = Api.ConnectionStringFor(ApiFactory.AppDatabase);
        configuration["Database:MigrateOnStartup"] = "true";

        LargeSeedCommand.UseItsDatabase(configuration);

        var swapped = new SqlConnectionStringBuilder(configuration.GetConnectionString("RentalMimic"));
        var original = new SqlConnectionStringBuilder(Api.ConnectionStringFor(ApiFactory.AppDatabase));
        Assert.Equal((LargeSeedCommand.Database, original.DataSource), (swapped.InitialCatalog, swapped.DataSource));
        Assert.Equal("false", configuration["Database:MigrateOnStartup"]);
    }

    [Fact]
    public async Task The_command_refuses_outside_Development()
    {
        var output = new StringWriter();

        var exitCode = await LargeSeedCommand.RunAsync(Api.Services, output, Ct);

        Assert.Equal(1, exitCode);
        Assert.Contains("only in the Development environment", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The development seed, then the large one; also the last order the development seed made.</summary>
    private async Task<(LargeSeedResult Result, int LastSeededOrder)> FillAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        await ActivatorUtilities.CreateInstance<DevSeeder>(scope.ServiceProvider).SeedAsync(TestUsers.Password, Ct);
        var lastSeeded = await Api.QueryAsync(db => db.Set<Order>().MaxAsync(o => o.Id, Ct));
        return (await ActivatorUtilities.CreateInstance<LargeSeeder>(scope.ServiceProvider).FillAsync(Size, TextWriter.Null, Ct), lastSeeded);
    }

    /// <summary>Pairs of live bookings of one asset whose blocked periods meet.</summary>
    private Task<int> OverlapsAsync() => Api.QueryAsync(db => (
        from a in db.Set<Booking>()
        join b in db.Set<Booking>() on a.AssetId equals b.AssetId
        where a.Id < b.Id
            && a.Status == BookingStatus.Active && b.Status == BookingStatus.Active
            && a.StartAt < b.BlockedUntil && b.StartAt < a.BlockedUntil
        select a.Id).CountAsync(Ct));
}

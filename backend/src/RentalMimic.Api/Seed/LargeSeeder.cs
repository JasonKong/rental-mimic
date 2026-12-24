using System.Data;
using System.Globalization;
using Bogus;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Transfers;

namespace RentalMimic.Api.Seed;

/// <summary>How many assets and bookings the database should end up with, roughly for bookings.</summary>
public sealed record LargeSeedSize(int Assets, int Bookings)
{
    public static readonly LargeSeedSize Default = new(10_000, 100_000);
}

public sealed record LargeSeedResult(
    int Assets,
    int Orders,
    int OrderBookings,
    int MaintenanceBookings,
    int ReleasedHolds,
    int TotalAssets,
    int TotalBookings,
    int ReceivedTransfers,
    int RequestedTransfers);

/// <summary>
/// Grows a seeded database to a <see cref="LargeSeedSize"/>, for <see cref="LargeSeedCommand"/>. The new assets copy the seed's mix of products
/// and branches. Each new asset then gets a run of bookings from <see cref="DaysBack"/> days ago to
/// <see cref="DaysAhead"/> days ahead, one after another with gaps, so none overlap: mostly
/// orders of one line and one or two units, priced by <see cref="PriceCalculator"/> from the
/// branch's price list, in the status their dates give them (closed in the past, on rent now,
/// reserved ahead), with some cancelled; also maintenance blocks, released holds, and quotes,
/// which book nothing. Rows are written in batches through EF Core, without going through the
/// availability service: one batch per <see cref="BatchSize"/> orders.
/// <para>
/// From M8, in a region with another branch, about one new asset in twenty arrived from that branch
/// by a transfer received before its first booking, and about one in a hundred has a transfer to it
/// requested after its last. They draw from their own random values, so the rest of the data is as
/// it was before M8.
/// </para>
/// </summary>
public sealed class LargeSeeder(AppDbContext db, IPricingService pricing, IBranchCalendar calendar, TimeProvider time)
{
    public const int DaysBack = 120;
    public const int DaysAhead = 30;
    private const int BatchSize = 1_000;

    private sealed record BranchInfo(int Id, string Code, string TimeZoneId, Dictionary<DateOnly, CalendarDay> OpenDays, int By);

    private sealed record Pending(Order Order, int[] Assets, OrderStatus Status, int TurnaroundMinutes, string TimeZoneId);

    /// <summary>A transfer with its one unit's booking, who requested it and when.</summary>
    private sealed record PendingTransfer(Transfer Transfer, Booking Booking, string ToCode, DateTimeOffset RequestedAt, int RequestedBy);

    private readonly Randomizer _random = new(CatalogueSeedData.RandomSeed + 11);
    private readonly Randomizer _transferRandom = new(CatalogueSeedData.RandomSeed + 13);
    private readonly List<Pending> _orders = [];
    private readonly List<Booking> _blocks = [];
    private readonly List<PendingTransfer> _transfers = [];
    private int _orderCount;
    private int _orderBookings;
    private int _maintenance;
    private int _holds;
    private int _received;
    private int _requested;

    /// <summary>Fills the database to <paramref name="size"/>, writing a line to <paramref name="progress"/> after each branch.</summary>
    public async Task<LargeSeedResult> FillAsync(LargeSeedSize size, TextWriter progress, CancellationToken ct)
    {
        // A batch of a thousand orders can take a while on a small or emulated SQL Server.
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        var now = time.GetUtcNow();
        var added = await AddAssetsAsync(size.Assets, ct);
        // A customer with a list of its own is left out: every order of a product is priced from one
        // template quote, from the branch's list, with the customer's discount.
        var ownLists = db.PriceLists().Where(l => l.CustomerId != null);
        var customers = await db.Customers()
            .Where(c => c.IsActive && !ownLists.Any(l => l.CustomerId == c.Id))
            .OrderBy(c => c.Id)
            .Select(c => new QuotedCustomer(c.Id, c.Code, c.Name, c.DiscountPercent))
            .ToListAsync(ct);
        var adminId = await db.Users.Where(u => u.Email == SeedData.AdminEmail).Select(u => u.Id).SingleAsync(ct);
        var staff = (await db.Users.Where(u => u.HomeBranchId != null).Select(u => new { u.Id, Branch = u.HomeBranchId!.Value }).ToListAsync(ct))
            .GroupBy(u => u.Branch)
            .ToDictionary(g => g.Key, g => g.Min(u => u.Id));
        var turnaround = await db.Products().ToDictionaryAsync(p => p.Id, p => p.TurnaroundMinutes, ct);
        var active = await db.Branches().Where(b => b.IsActive).OrderBy(b => b.Code).Select(b => new { b.Id, b.RegionId }).ToListAsync(ct);
        var managers = await db.Users.Where(u => u.RegionId != null && u.HomeBranchId == null)
            .GroupBy(u => u.RegionId!.Value)
            .Select(g => new { Region = g.Key, Id = g.Min(u => u.Id) })
            .ToDictionaryAsync(m => m.Region, m => m.Id, ct);
        var branches = new Dictionary<int, BranchInfo>();
        async Task<BranchInfo> BranchInfoAsync(int id) =>
            branches.TryGetValue(id, out var known) ? known : branches[id] = await BranchAsync(id, staff.GetValueOrDefault(id, adminId), now, ct);

        // Each new asset books about this many times; holds are on top and take no time.
        var perAsset = (double)(size.Bookings - await db.Bookings().CountAsync(ct)) / added.Count / 1.05;
        var window = TimeSpan.FromDays(DaysBack + DaysAhead);

        foreach (var group in added.GroupBy(a => a.BranchId).OrderBy(g => g.Key))
        {
            var branch = await BranchInfoAsync(group.Key);
            var region = active.FirstOrDefault(b => b.Id == group.Key)?.RegionId;
            var partner = active.FirstOrDefault(b => b.RegionId == region && b.Id != group.Key) is { } other ? await BranchInfoAsync(other.Id) : null;
            var manager = region is { } r ? managers.GetValueOrDefault(r, adminId) : adminId;
            foreach (var product in group.GroupBy(a => a.ProductId).OrderBy(g => g.Key))
            {
                var template = await TemplateAsync(branch, product.Key, customers[0].Id, now, ct);
                if (template is null)
                {
                    continue;
                }

                var minutes = turnaround[product.Key];
                var cycle = window / perAsset;
                int[] assets = [.. product.Select(a => a.Id)];
                foreach (var asset in assets)
                {
                    if (partner is not null && _transferRandom.Number(1, 20) == 1)
                    {
                        ArrivedBy(partner, branch, manager, asset, now);
                    }
                }

                var left = Schedule(branch, template, minutes, assets, customers, cycle, now);
                foreach (var (asset, free) in left.OrderBy(a => a.Asset))
                {
                    if (partner is not null && _transferRandom.Number(1, 100) == 1)
                    {
                        RequestedAfter(branch, partner, manager, asset, free, now);
                    }
                }

                if (_orders.Count >= BatchSize)
                {
                    await SaveAsync(branch.By, ct);
                }
            }

            await SaveAsync(branch.By, ct);
            await progress.WriteLineAsync($"{branch.Code} done: {_orderCount} orders and {_orderBookings} order bookings so far.");
        }

        await SaveInvoiceCountersAsync(ct);
        await SaveCreditNoteCountersAsync(ct);
        return new LargeSeedResult(
            added.Count,
            _orderCount,
            _orderBookings,
            _maintenance,
            _holds,
            await db.Assets().CountAsync(ct),
            await db.Bookings().CountAsync(ct),
            _received,
            _requested);
    }

    /// <summary>
    /// Adds assets in proportion to the seed's in-service assets of each product at each branch,
    /// with tags that carry on from the seed's, and returns them.
    /// </summary>
    private async Task<List<Asset>> AddAssetsAsync(int target, CancellationToken ct)
    {
        var existing = await db.Assets().Select(a => new { a.ProductId, a.BranchId, a.AssetTag, a.Status }).ToListAsync(ct);
        var active = await db.Branches().Where(b => b.IsActive).Select(b => b.Id).ToListAsync(ct);
        var pairs = existing
            .Where(a => a.Status == AssetStatus.InService && active.Contains(a.BranchId))
            .GroupBy(a => (a.ProductId, a.BranchId))
            .Select(g => (g.Key.ProductId, g.Key.BranchId, Count: g.Count(), Prefix: g.First().AssetTag[..3]))
            .OrderBy(p => p.ProductId)
            .ThenBy(p => p.BranchId)
            .ToList();
        var next = existing
            .GroupBy(a => a.AssetTag[..3])
            .ToDictionary(g => g.Key, g => g.Max(a => int.Parse(a.AssetTag[4..], CultureInfo.InvariantCulture)));

        var wanted = target - existing.Count;
        var weight = pairs.Sum(p => p.Count);
        var assets = new List<Asset>(wanted);
        foreach (var pair in pairs)
        {
            for (var i = 0; i < wanted * pair.Count / weight; i++)
            {
                assets.Add(NewAsset(pair.ProductId, pair.BranchId, pair.Prefix, next));
            }
        }

        while (assets.Count < wanted)
        {
            var pair = pairs[_random.Number(0, pairs.Count - 1)];
            assets.Add(NewAsset(pair.ProductId, pair.BranchId, pair.Prefix, next));
        }

        foreach (var batch in assets.Chunk(2_000))
        {
            db.AddRange(batch);
            await db.SaveChangesAsync(ct);
        }

        db.ChangeTracker.Clear();
        return assets;
    }

    private Asset NewAsset(int productId, int branchId, string prefix, Dictionary<string, int> next)
    {
        var number = next[prefix] = next[prefix] + 1;
        if (number > 9_999)
        {
            throw new InvalidOperationException($"Tags with the prefix {prefix} have run out of numbers.");
        }

        return new Asset
        {
            ProductId = productId,
            BranchId = branchId,
            AssetTag = $"{prefix}-{number:D4}",
            SerialNumber = "LG" + _random.Number(10_000_000, 99_999_999).ToString(CultureInfo.InvariantCulture),
            Status = AssetStatus.InService,
            AcquiredOn = new DateOnly(2019, 1, 1).AddDays(_random.Number(0, 2_800)),
        };
    }

    private async Task<BranchInfo> BranchAsync(int branchId, int by, DateTimeOffset now, CancellationToken ct)
    {
        var branch = await db.Branches().Where(b => b.Id == branchId).Select(b => new { b.Code, b.TimeZoneId }).SingleAsync(ct);
        var today = BranchRules.LocalDate(now, branch.TimeZoneId);
        var days = (await calendar.GetAsync(branchId, today.AddDays(-DaysBack - 21), today.AddDays(DaysAhead + 30), ct) ?? [])
            .Where(d => d.IsOpen)
            .ToDictionary(d => d.Date);
        return new BranchInfo(branchId, branch.Code, branch.TimeZoneId, days, by);
    }

    /// <summary>The branch's price list, tax and rates for the product, from a quote; null if it has no price.</summary>
    private async Task<PricedQuote?> TemplateAsync(BranchInfo branch, int productId, int customerId, DateTimeOffset now, CancellationToken ct)
    {
        var day = Open(branch, BranchRules.LocalDate(now, branch.TimeZoneId).AddDays(1), 1);
        if (day is null)
        {
            return null;
        }

        var (pickup, @return) = Times(branch, day.Value, day.Value);
        var result = await pricing.QuoteAsync(new QuoteQuery(branch.Id, pickup, @return, [new QuoteLineRequest(productId, 1)], customerId), ct);
        return result is QuoteResult.Priced priced ? priced.Quote : null;
    }

    /// <summary>
    /// Books the product's new assets one after another through the window: the asset free
    /// soonest takes the next booking, after a gap that makes the average cycle about
    /// <paramref name="cycle"/> long. Returns the assets free after the window, with the time each
    /// is free from.
    /// </summary>
    private List<(int Asset, DateTimeOffset Free)> Schedule(
        BranchInfo branch, PricedQuote template, int turnaround, int[] assets, List<QuotedCustomer> customers, TimeSpan cycle, DateTimeOffset now)
    {
        var start = now.AddDays(-DaysBack);
        var end = now.AddDays(DaysAhead);
        var free = new PriorityQueue<int, DateTimeOffset>();
        foreach (var asset in assets)
        {
            free.Enqueue(asset, start.AddHours(_random.Number(0, (int)cycle.TotalHours)));
        }

        while (free.TryPeek(out _, out var next) && next < end)
        {
            var (asset, from) = (free.Dequeue(), next);
            var gap = TimeSpan.FromHours(_random.Number(0, (int)Math.Max(cycle.TotalHours - 4 * 24, 24) * 2));
            var pickupDay = Open(branch, BranchRules.LocalDate(from + gap, branch.TimeZoneId), 1);
            if (pickupDay is not { } first)
            {
                continue;
            }

            var roll = _random.Number(1, 100);
            if (roll <= 4)
            {
                free.Enqueue(asset, Maintenance(branch, asset, first, from));
                continue;
            }

            var lastDay = Open(branch, first.AddDays(Duration()), 1) ?? first;
            var (localPickup, localReturn) = Times(branch, first, lastDay);
            var pickupAt = BranchTime.ToInstant(localPickup, branch.TimeZoneId)!.Value;
            var returnAt = BranchTime.ToInstant(localReturn, branch.TimeZoneId)!.Value;
            if (pickupAt < from)
            {
                free.Enqueue(asset, from.AddDays(1));
                continue;
            }

            var status = StatusFor(pickupAt, returnAt, now, roll);
            // Each unit with the time it was free from.
            var units = new List<(int Asset, DateTimeOffset Free)> { (asset, from) };
            if (status is not OrderStatus.Quote && _random.Number(1, 5) == 1 && free.TryPeek(out _, out var otherFree) && otherFree <= pickupAt)
            {
                units.Add((free.Dequeue(), otherFree));
            }

            var customer = customers[_random.Number(0, customers.Count - 1)];
            var order = NewOrder(branch, template, customer, units.Count, localPickup, localReturn, pickupAt, returnAt);
            _orders.Add(new Pending(order, [.. units.Select(u => u.Asset)], status, turnaround, branch.TimeZoneId));
            if (_random.Number(1, 20) == 1)
            {
                _blocks.Add(ReleasedHold(asset, pickupAt, returnAt));
            }

            // A quote or a cancelled order leaves its units free: each goes back a day after the time
            // it was free from, its own, since a second unit may have been free later than the first.
            foreach (var (unit, freeFrom) in units)
            {
                free.Enqueue(unit, status is OrderStatus.Quote or OrderStatus.Cancelled
                    ? freeFrom.AddDays(1)
                    : BookingOverlap.BlockedUntil(returnAt, turnaround));
            }
        }

        return [.. free.UnorderedItems];
    }

    /// <summary>
    /// A transfer that brought the asset from <paramref name="from"/> to its branch a few days
    /// before the window, so before its first booking: dispatched an hour after the source opened,
    /// received the next open day an hour before the destination closed (M8).
    /// </summary>
    private void ArrivedBy(BranchInfo from, BranchInfo to, int requestedBy, int asset, DateTimeOffset now)
    {
        var before = BranchRules.LocalDate(now.AddDays(-DaysBack), from.TimeZoneId).AddDays(-_transferRandom.Number(2, 7));
        if (Open(from, before, -1) is not { } dispatchDay || Open(to, dispatchDay.AddDays(1), 1) is not { } arriveDay)
        {
            return;
        }

        var dispatchAt = BranchTime.ToInstant(Times(from, dispatchDay, dispatchDay).Pickup, from.TimeZoneId)!.Value;
        var arriveAt = BranchTime.ToInstant(Times(to, arriveDay, arriveDay).Return, to.TimeZoneId)!.Value;
        var receivedAt = arriveAt.AddMinutes(-20);
        if (receivedAt >= now.AddDays(-DaysBack))
        {
            return;
        }

        var transfer = NewTransfer(from, to, dispatchDay, dispatchAt, arriveDay, arriveAt);
        (transfer.Status, transfer.DispatchedAt, transfer.DispatchedBy, transfer.ReceivedAt, transfer.ReceivedBy) =
            (TransferStatus.Received, dispatchAt.AddMinutes(10), from.By, receivedAt, to.By);
        _transfers.Add(new PendingTransfer(transfer, TransferBooking(asset, dispatchAt, receivedAt, receivedAt), to.Code, dispatchAt.AddDays(-2), requestedBy));
        _received++;
    }

    /// <summary>
    /// A transfer of the asset to <paramref name="to"/>, requested in the last days, to go the open
    /// day after it is <paramref name="free"/>, past its last booking (M8).
    /// </summary>
    private void RequestedAfter(BranchInfo from, BranchInfo to, int requestedBy, int asset, DateTimeOffset free, DateTimeOffset now)
    {
        if (Open(from, BranchRules.LocalDate(free, from.TimeZoneId).AddDays(1), 1) is not { } dispatchDay
            || Open(to, dispatchDay.AddDays(1), 1) is not { } arriveDay)
        {
            return;
        }

        var dispatchAt = BranchTime.ToInstant(Times(from, dispatchDay, dispatchDay).Pickup, from.TimeZoneId)!.Value;
        var arriveAt = BranchTime.ToInstant(Times(to, arriveDay, arriveDay).Return, to.TimeZoneId)!.Value;
        _transfers.Add(new PendingTransfer(
            NewTransfer(from, to, dispatchDay, dispatchAt, arriveDay, arriveAt),
            TransferBooking(asset, dispatchAt, arriveAt, TransferBookings.OpenEnd),
            to.Code,
            now.AddHours(-_transferRandom.Number(1, 72)),
            requestedBy));
        _requested++;
    }

    private static Transfer NewTransfer(BranchInfo from, BranchInfo to, DateOnly dispatchDay, DateTimeOffset dispatchAt, DateOnly arriveDay, DateTimeOffset arriveAt) =>
        new()
        {
            FromBranchId = from.Id,
            ToBranchId = to.Id,
            DispatchAt = dispatchAt,
            ArriveAt = arriveAt,
            DispatchDate = dispatchDay,
            ArriveDate = arriveDay,
        };

    private static Booking TransferBooking(int asset, DateTimeOffset startAt, DateTimeOffset endAt, DateTimeOffset blockedUntil) =>
        new()
        {
            GroupId = Guid.NewGuid(),
            AssetId = asset,
            Kind = BookingKind.Transfer,
            StartAt = startAt,
            EndAt = endAt,
            BlockedUntil = blockedUntil,
        };

    /// <summary>Rental length in days after the pickup day: mostly short, sometimes a week or two.</summary>
    private int Duration() => _random.Number(1, 100) switch
    {
        <= 10 => 0,
        <= 35 => 1,
        <= 55 => 2,
        <= 70 => 3,
        <= 85 => _random.Number(4, 7),
        _ => _random.Number(8, 14),
    };

    private static OrderStatus StatusFor(DateTimeOffset pickupAt, DateTimeOffset returnAt, DateTimeOffset now, int roll)
    {
        if (roll >= 97)
        {
            return OrderStatus.Cancelled;
        }

        if (returnAt < now)
        {
            // A few of the last days' returns are overdue: still on rent.
            return returnAt < now.AddDays(-3) ? OrderStatus.Closed
                : roll <= 15 ? OrderStatus.OnRent
                : returnAt < now.AddDays(-1) ? OrderStatus.Closed
                : OrderStatus.Returned;
        }

        if (pickupAt <= now)
        {
            return OrderStatus.OnRent;
        }

        return roll >= 88 ? OrderStatus.Quote : OrderStatus.Reserved;
    }

    private DateTimeOffset Maintenance(BranchInfo branch, int asset, DateOnly day, DateTimeOffset from)
    {
        var lastDay = Open(branch, day.AddDays(_random.Number(0, 2)), 1) ?? day;
        var (localStart, localEnd) = Times(branch, day, lastDay);
        var startAt = BranchTime.ToInstant(localStart, branch.TimeZoneId)!.Value;
        var endAt = BranchTime.ToInstant(localEnd, branch.TimeZoneId)!.Value;
        if (startAt < from)
        {
            return from.AddDays(1);
        }

        _blocks.Add(new Booking
        {
            GroupId = Guid.NewGuid(),
            AssetId = asset,
            Kind = BookingKind.Maintenance,
            StartAt = startAt,
            EndAt = endAt,
            BlockedUntil = endAt,
            Note = "Scheduled service",
        });
        _maintenance++;
        return endAt;
    }

    /// <summary>A hold made while an order was being put together, which expired and was released.</summary>
    private Booking ReleasedHold(int asset, DateTimeOffset pickupAt, DateTimeOffset returnAt)
    {
        _holds++;
        var madeAt = pickupAt.AddDays(-_random.Number(1, 10));
        return new Booking
        {
            GroupId = Guid.NewGuid(),
            AssetId = asset,
            Kind = BookingKind.Hold,
            StartAt = pickupAt,
            EndAt = returnAt,
            BlockedUntil = returnAt,
            Status = BookingStatus.Released,
            ExpiresAt = madeAt.AddMinutes(15),
        };
    }

    private Order NewOrder(
        BranchInfo branch,
        PricedQuote template,
        QuotedCustomer customer,
        int quantity,
        DateTime localPickup,
        DateTime localReturn,
        DateTimeOffset pickupAt,
        DateTimeOffset returnAt)
    {
        var product = template.Products[0];
        var quote = PriceCalculator.Calculate(new PricingInput(
            localPickup, localReturn, [new PricingLine(product.ProductId, quantity, product.Rates)], customer.DiscountPercent, template.TaxRate));
        var order = new Order { BranchId = branch.Id, Status = OrderStatus.Quote };
        OrderPricing.Reprice(order, template with { PickupAt = pickupAt, ReturnAt = returnAt, Customer = customer, Quote = quote }, localPickup, localReturn);
        return order;
    }

    /// <summary>
    /// Writes the pending orders with their numbers, statuses and events, then their bookings, then
    /// the units that link the two, and the other bookings made meanwhile.
    /// </summary>
    private async Task SaveAsync(int by, CancellationToken ct)
    {
        if (_orders.Count == 0 && _blocks.Count == 0 && _transfers.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var first = await NumbersAsync(_orders.Count, ct);
        var codes = await db.Branches().ToDictionaryAsync(b => b.Id, b => b.Code, ct);
        foreach (var (id, code) in codes)
        {
            _branchCodes[id] = code;
        }

        foreach (var (pending, index) in _orders.Select((p, i) => (p, i)))
        {
            var order = pending.Order;
            order.Number = OrderNumber.For(codes[order.BranchId], first + index);
            Story(order, pending.Status, pending.TimeZoneId, now, by);
        }

        db.AddRange(_orders.Select(p => p.Order));
        db.AddRange(_blocks);
        db.AddRange(_transfers.Select(t => t.Transfer));
        await db.SaveChangesAsync(ct);

        // A transfer's booking names it, so it follows the transfer, whose number the database gives.
        foreach (var pending in _transfers)
        {
            pending.Booking.Note = $"{pending.Transfer.Number} to {pending.ToCode}";
        }

        db.AddRange(_transfers.Select(t => t.Booking));

        var bookings = new List<(Pending Order, Booking Booking)>();
        foreach (var pending in _orders.Where(p => p.Status is not OrderStatus.Quote))
        {
            var order = pending.Order;
            var line = order.Lines[0];
            var endAt = order.ActualReturnAt ?? order.ReturnAt;
            var group = Guid.NewGuid();
            foreach (var asset in pending.Assets)
            {
                bookings.Add((pending, new Booking
                {
                    GroupId = group,
                    AssetId = asset,
                    Kind = BookingKind.Order,
                    StartAt = order.PickupAt,
                    EndAt = endAt,
                    BlockedUntil = BookingOverlap.BlockedUntil(endAt, pending.TurnaroundMinutes),
                    Status = pending.Status is OrderStatus.Cancelled ? BookingStatus.Released : BookingStatus.Active,
                    OrderLineId = line.Id,
                }));
            }
        }

        db.AddRange(bookings.Select(b => b.Booking));
        await db.SaveChangesAsync(ct);

        foreach (var (pending, booking) in bookings)
        {
            var order = pending.Order;
            order.Lines[0].Assets.Add(new OrderLineAsset
            {
                AssetId = booking.AssetId,
                BookingId = booking.Id,
                PickedUpAt = order.ActualPickupAt,
                ReturnedAt = order.ActualReturnAt,
                ReturnCondition = order.ActualReturnAt is null ? null : ReturnCondition.Good,
            });
        }

        foreach (var pending in _transfers)
        {
            pending.Transfer.Assets.Add(new TransferAsset { AssetId = pending.Booking.AssetId, BookingId = pending.Booking.Id });
        }

        await db.SaveChangesAsync(ct);

        // The audit columns record when the seed ran; a transfer was requested when its story began.
        foreach (var pending in _transfers)
        {
            await db.Transfers()
                .Where(t => t.Id == pending.Transfer.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.CreatedAt, pending.RequestedAt).SetProperty(t => t.CreatedBy, pending.RequestedBy), ct);
        }

        await AddInvoicesAsync(by, now, ct);

        _orderCount += _orders.Count;
        _orderBookings += bookings.Count;
        _orders.Clear();
        _blocks.Clear();
        _transfers.Clear();
        db.ChangeTracker.Clear();
    }

    private Dictionary<int, (int RegionId, string RegionCode)>? _regions;
    private Dictionary<int, (string Sku, string Name, string Category)>? _products;
    private readonly Dictionary<int, int> _invoiceCounts = [];
    private const int CreditedOneIn = 20;

    private readonly Dictionary<int, int> _creditCounts = [];
    private int _invoiced;
    private readonly Dictionary<int, string> _branchCodes = [];

    /// <summary>
    /// A closed order's invoice and the card payment that settled it (M17), so revenue and its
    /// payments can be measured at size. Numbers continue each region's counter, which is saved at
    /// the end. The invoice copies the order's one line and has no charge, deposit or write-off.
    /// </summary>
    private async Task AddInvoicesAsync(int by, DateTimeOffset now, CancellationToken ct)
    {
        _regions ??= await db.Branches().Select(b => new { b.Id, b.RegionId, b.Region.Code }).ToDictionaryAsync(b => b.Id, b => (b.RegionId, b.Code), ct);
        _products ??= await (
            from p in db.Products()
            join c in db.Set<Category>() on p.CategoryId equals c.Id
            select new { p.Id, p.Sku, p.Name, Category = c.Name }).ToDictionaryAsync(p => p.Id, p => (p.Sku, p.Name, p.Category), ct);
        var branchNames = await db.Branches().ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        var customers = await db.Customers().ToDictionaryAsync(c => c.Id, c => (c.Code, c.Name), ct);
        var credit = new List<(Invoice, Order)>();
        foreach (var pending in _orders.Where(p => p.Status is OrderStatus.Closed))
        {
            var order = pending.Order;
            var (regionId, regionCode) = _regions[order.BranchId];
            if (!_invoiceCounts.TryGetValue(regionId, out var last))
            {
                last = await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX([Last]), 0) AS [Value] FROM [InvoiceCounters] WHERE [RegionId] = {regionId}").SingleAsync(ct);
            }

            _invoiceCounts[regionId] = ++last;
            var line = order.Lines[0];
            var product = _products[line.ProductId];
            var (customerCode, customerName) = customers[order.CustomerId];
            var issuedAt = Earlier(order.ActualReturnAt!.Value.AddDays(1), now.AddMinutes(-10));
            Money MoneyOf(decimal amount) => Money.Of(amount, order.Currency);
            var lines = new List<InvoiceLine>
            {
                new(product.Sku, product.Name, line.Quantity, line.IsHalfDay, line.ChargeableDays, [], MoneyOf(line.Gross), MoneyOf(line.Gross), MoneyOf(line.Discount), MoneyOf(line.Net), [], product.Category),
            };
            var invoice = new Invoice
            {
                OrderId = order.Id,
                Number = InvoiceNumber.For(regionCode, last),
                IssuedAt = issuedAt,
                Currency = order.Currency,
                TaxRate = order.TaxRate,
                OrderNumber = order.Number,
                CustomerCode = customerCode,
                CustomerName = customerName,
                BranchCode = _branchCodes[order.BranchId],
                BranchName = branchNames[order.BranchId],
                Lines = OrderJson.Write(lines),
                ChargeLines = "[]",
                Gross = order.Gross,
                Discount = order.Discount,
                Subtotal = order.Subtotal,
                HireTax = order.Tax,
                ChargesNet = 0m,
                ChargesTax = 0m,
                Total = order.Total,
                PaidAtBranch = order.Total,
            };
            db.Add(invoice);
            if (++_invoiced % CreditedOneIn == 0)
            {
                credit.Add((invoice, order));
            }

            db.Add(new OrderPayment
            {
                OrderId = order.Id,
                Kind = PaymentKind.Payment,
                Method = PaymentMethod.Card,
                Amount = order.Total,
                At = issuedAt.AddMinutes(-5),
                TakenBy = by,
            });
        }

        await db.SaveChangesAsync(ct);
        await AddCreditNotesAsync(credit, by, now, ct);
    }

    /// <summary>
    /// A credit note (M21) of up to 20.00 off each of these invoices' one line, so the reports are
    /// measured with them. Nine in ten are refunded; the rest are still owed.
    /// </summary>
    private async Task AddCreditNotesAsync(List<(Invoice Invoice, Order Order)> invoiced, int by, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var (invoice, order) in invoiced)
        {
            var (regionId, regionCode) = _regions![order.BranchId];
            if (!_creditCounts.TryGetValue(regionId, out var last))
            {
                last = await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX([Last]), 0) AS [Value] FROM [CreditNoteCounters] WHERE [RegionId] = {regionId}").SingleAsync(ct);
            }

            var number = _creditCounts[regionId] = last + 1;
            var net = Math.Min(20m, order.Lines[0].Net);
            var tax = SettlementCalculator.TaxOf(net, order.TaxRate);
            var issuedAt = Earlier(invoice.IssuedAt.AddDays(2), now.AddMinutes(-8));
            db.Add(new CreditNote
            {
                InvoiceId = invoice.Id,
                OrderId = order.Id,
                Number = CreditNoteNumber.For(regionCode, number),
                IssuedAt = issuedAt,
                IssuedBy = by,
                Reason = "A day billed too many",
                Lines = OrderJson.Write(new List<CreditNoteLine>
                {
                    new(CreditLineKind.Hire, 0, _products![order.Lines[0].ProductId].Name, Money.Of(net, order.Currency)),
                }),
                HireNet = net,
                HireTax = tax,
                Total = net + tax,
            });
            if (number % 10 != 0)
            {
                db.Add(new OrderPayment
                {
                    OrderId = order.Id,
                    Kind = PaymentKind.Refund,
                    Method = PaymentMethod.Card,
                    Amount = net + tax,
                    At = issuedAt.AddMinutes(1),
                    TakenBy = by,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SaveCreditNoteCountersAsync(CancellationToken ct)
    {
        foreach (var (regionId, last) in _creditCounts)
        {
            await db.Database.ExecuteSqlAsync($"""
                MERGE [CreditNoteCounters] AS counter
                USING (SELECT {regionId} AS [RegionId]) AS wanted ON counter.[RegionId] = wanted.[RegionId]
                WHEN MATCHED THEN UPDATE SET counter.[Last] = {last}
                WHEN NOT MATCHED THEN INSERT ([RegionId], [Last]) VALUES ({regionId}, {last});
                """, ct);
        }
    }

    private async Task SaveInvoiceCountersAsync(CancellationToken ct)
    {
        foreach (var (regionId, last) in _invoiceCounts)
        {
            await db.Database.ExecuteSqlAsync($"""
                MERGE [InvoiceCounters] AS counter
                USING (SELECT {regionId} AS [RegionId]) AS wanted ON counter.[RegionId] = wanted.[RegionId]
                WHEN MATCHED THEN UPDATE SET counter.[Last] = {last}
                WHEN NOT MATCHED THEN INSERT ([RegionId], [Last]) VALUES ({regionId}, {last});
                """, ct);
        }
    }

    /// <summary>The order's actual times and its events, as the API would have recorded them on the way to its status.</summary>
    private void Story(Order order, OrderStatus status, string timeZoneId, DateTimeOffset now, int by)
    {
        var createdAt = Earlier(order.PickupAt.AddDays(-_random.Number(1, 14)), now.AddHours(-_random.Number(1, 72)));
        order.QuoteValidUntil = OrderStateMachine.QuoteValidUntil(BranchRules.LocalDate(createdAt, timeZoneId));
        order.Events.Add(OrderEndpoints.Event(OrderEventType.Created, null, OrderStatus.Quote, createdAt, by, new(Total: OrderPricing.TotalOf(order))));
        order.Status = status;
        if (status is OrderStatus.Quote)
        {
            return;
        }

        var at = createdAt.AddHours(1);
        order.Events.Add(OrderEndpoints.Event(OrderEventType.Confirmed, OrderStatus.Quote, OrderStatus.Reserved, at, by, new(Total: OrderPricing.TotalOf(order))));
        if (status is OrderStatus.Cancelled)
        {
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.Cancelled, OrderStatus.Reserved, OrderStatus.Cancelled, Earlier(at.AddDays(1), now.AddMinutes(-10)), by, new(Reason: "Customer postponed the job")));
            return;
        }

        if (status is OrderStatus.Reserved)
        {
            return;
        }

        order.ActualPickupAt = order.PickupAt.AddMinutes(10);
        order.Events.Add(OrderEndpoints.Event(OrderEventType.CheckedOut, OrderStatus.Reserved, OrderStatus.OnRent, order.ActualPickupAt.Value, by, null));
        if (status is OrderStatus.OnRent)
        {
            return;
        }

        order.ActualReturnAt = order.ReturnAt.AddMinutes(-20);
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.CheckedIn, OrderStatus.OnRent, OrderStatus.Returned, order.ActualReturnAt.Value, by, new(Total: OrderPricing.TotalOf(order))));
        if (status is OrderStatus.Closed)
        {
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.Closed, OrderStatus.Returned, OrderStatus.Closed, Earlier(order.ActualReturnAt.Value.AddDays(1), now.AddMinutes(-10)), by, new(Total: OrderPricing.TotalOf(order))));
        }
    }

    /// <summary>The first of <paramref name="count"/> consecutive order numbers, taken from the sequence in one call.</summary>
    private async Task<long> NumbersAsync(int count, CancellationToken ct)
    {
        if (count == 0)
        {
            return 0;
        }

        var connection = (SqlConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "sys.sp_sequence_get_range";
            command.CommandType = CommandType.StoredProcedure;
            command.Parameters.AddWithValue("@sequence_name", OrdersDb.NumberSequence);
            command.Parameters.AddWithValue("@range_size", (long)count);
            var first = command.Parameters.Add("@range_first_value", SqlDbType.Variant);
            first.Direction = ParameterDirection.Output;
            await command.ExecuteNonQueryAsync(ct);
            return Convert.ToInt64(first.Value, CultureInfo.InvariantCulture);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static (DateTime Pickup, DateTime Return) Times(BranchInfo branch, DateOnly first, DateOnly last) =>
        (first.ToDateTime(branch.OpenDays[first].OpensAt!.Value.AddHours(1)), last.ToDateTime(branch.OpenDays[last].ClosesAt!.Value.AddHours(-1)));

    /// <summary>The first open day from <paramref name="date"/> in the direction of <paramref name="step"/>, within the calendar read.</summary>
    private static DateOnly? Open(BranchInfo branch, DateOnly date, int step)
    {
        for (var i = 0; i < 14; i++, date = date.AddDays(step))
        {
            if (branch.OpenDays.ContainsKey(date))
            {
                return date;
            }
        }

        return null;
    }

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

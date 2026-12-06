using System.Data;
using System.Globalization;
using Bogus;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Seed;

/// <summary>How many assets and bookings the database should end up with, roughly for bookings.</summary>
public sealed record LargeSeedSize(int Assets, int Bookings)
{
    public static readonly LargeSeedSize Default = new(10_000, 100_000);
}

public sealed record LargeSeedResult(
    int Assets, int Orders, int OrderBookings, int MaintenanceBookings, int ReleasedHolds, int TotalAssets, int TotalBookings);

/// <summary>
/// Grows a seeded database to a <see cref="LargeSeedSize"/>, for <see cref="LargeSeedCommand"/>. The new assets copy the seed's mix of products
/// and branches. Each new asset then gets a run of bookings from <see cref="DaysBack"/> days ago to
/// <see cref="DaysAhead"/> days ahead, one after another with gaps, so none overlap: mostly
/// orders of one line and one or two units, priced by <see cref="PriceCalculator"/> from the
/// branch's price list, in the status their dates give them (closed in the past, on rent now,
/// reserved ahead), with some cancelled; also maintenance blocks, released holds, and quotes,
/// which book nothing. Rows are written in batches through EF Core, without going through the
/// availability service: one batch per <see cref="BatchSize"/> orders.
/// </summary>
public sealed class LargeSeeder(AppDbContext db, IPricingService pricing, IBranchCalendar calendar, TimeProvider time)
{
    public const int DaysBack = 120;
    public const int DaysAhead = 30;
    private const int BatchSize = 1_000;

    private sealed record BranchInfo(int Id, string Code, string TimeZoneId, Dictionary<DateOnly, CalendarDay> OpenDays, int By);

    private sealed record Pending(Order Order, int[] Assets, OrderStatus Status, int TurnaroundMinutes, string TimeZoneId);

    private readonly Randomizer _random = new(CatalogueSeedData.RandomSeed + 11);
    private readonly List<Pending> _orders = [];
    private readonly List<Booking> _blocks = [];
    private int _orderCount;
    private int _orderBookings;
    private int _maintenance;
    private int _holds;

    /// <summary>Fills the database to <paramref name="size"/>, writing a line to <paramref name="progress"/> after each branch.</summary>
    public async Task<LargeSeedResult> FillAsync(LargeSeedSize size, TextWriter progress, CancellationToken ct)
    {
        // A batch of a thousand orders can take a while on a small or emulated SQL Server.
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        var now = time.GetUtcNow();
        var added = await AddAssetsAsync(size.Assets, ct);
        var customers = await db.Customers()
            .Where(c => c.IsActive)
            .OrderBy(c => c.Id)
            .Select(c => new QuotedCustomer(c.Id, c.Code, c.Name, c.DiscountPercent))
            .ToListAsync(ct);
        var adminId = await db.Users.Where(u => u.Email == SeedData.AdminEmail).Select(u => u.Id).SingleAsync(ct);
        var staff = (await db.Users.Where(u => u.HomeBranchId != null).Select(u => new { u.Id, Branch = u.HomeBranchId!.Value }).ToListAsync(ct))
            .GroupBy(u => u.Branch)
            .ToDictionary(g => g.Key, g => g.Min(u => u.Id));
        var turnaround = await db.Products().ToDictionaryAsync(p => p.Id, p => p.TurnaroundMinutes, ct);

        // Each new asset books about this many times; holds are on top and take no time.
        var perAsset = (double)(size.Bookings - await db.Bookings().CountAsync(ct)) / added.Count / 1.05;
        var window = TimeSpan.FromDays(DaysBack + DaysAhead);

        foreach (var group in added.GroupBy(a => a.BranchId).OrderBy(g => g.Key))
        {
            var branch = await BranchAsync(group.Key, staff.GetValueOrDefault(group.Key, adminId), now, ct);
            foreach (var product in group.GroupBy(a => a.ProductId).OrderBy(g => g.Key))
            {
                var template = await TemplateAsync(branch, product.Key, customers[0].Id, now, ct);
                if (template is null)
                {
                    continue;
                }

                var minutes = turnaround[product.Key];
                var cycle = window / perAsset;
                Schedule(branch, template, minutes, [.. product.Select(a => a.Id)], customers, cycle, now);
                if (_orders.Count >= BatchSize)
                {
                    await SaveAsync(branch.By, ct);
                }
            }

            await SaveAsync(branch.By, ct);
            await progress.WriteLineAsync($"{branch.Code} done: {_orderCount} orders and {_orderBookings} order bookings so far.");
        }

        return new LargeSeedResult(
            added.Count,
            _orderCount,
            _orderBookings,
            _maintenance,
            _holds,
            await db.Assets().CountAsync(ct),
            await db.Bookings().CountAsync(ct));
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
        var days = (await calendar.GetAsync(branchId, today.AddDays(-DaysBack - 7), today.AddDays(DaysAhead + 30), ct) ?? [])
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
    /// <paramref name="cycle"/> long.
    /// </summary>
    private void Schedule(
        BranchInfo branch, PricedQuote template, int turnaround, int[] assets, List<QuotedCustomer> customers, TimeSpan cycle, DateTimeOffset now)
    {
        var start = now.AddDays(-DaysBack);
        var end = now.AddDays(DaysAhead);
        var free = new PriorityQueue<int, DateTimeOffset>();
        foreach (var asset in assets)
        {
            free.Enqueue(asset, start.AddHours(_random.Number(0, (int)cycle.TotalHours)));
        }

        while (free.TryDequeue(out var asset, out var from) && from < end)
        {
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
    }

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
        if (_orders.Count == 0 && _blocks.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var first = await NumbersAsync(_orders.Count, ct);
        var codes = await db.Branches().ToDictionaryAsync(b => b.Id, b => b.Code, ct);
        foreach (var (pending, index) in _orders.Select((p, i) => (p, i)))
        {
            var order = pending.Order;
            order.Number = OrderNumber.For(codes[order.BranchId], first + index);
            Story(order, pending.Status, pending.TimeZoneId, now, by);
        }

        db.AddRange(_orders.Select(p => p.Order));
        db.AddRange(_blocks);
        await db.SaveChangesAsync(ct);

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

        await db.SaveChangesAsync(ct);
        _orderCount += _orders.Count;
        _orderBookings += bookings.Count;
        _orders.Clear();
        _blocks.Clear();
        db.ChangeTracker.Clear();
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

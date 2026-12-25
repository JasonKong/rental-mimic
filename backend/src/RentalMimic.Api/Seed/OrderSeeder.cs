using Bogus;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Seed;

/// <summary>
/// Adds <see cref="OrderSeedData"/>'s orders to every active branch that has no orders yet, inside
/// the seed's transaction. Each order is priced by the pricing service and its units allocated by
/// the availability service, as the API would; its events are written at plausible times before
/// the seed runs, by the branch's staff member. An order that cannot be placed, because a day has
/// no open day near it, no price applies or too few units are free, is left out.
/// </summary>
internal sealed class OrderSeeder(
    AppDbContext db,
    IPricingService pricing,
    IAvailabilityService availability,
    IBranchCalendar calendar,
    InvoiceIssuer invoices,
    CreditNoteIssuer creditNotes,
    DebitNoteIssuer debitNotes,
    TimeProvider time)
{
    private sealed record BranchInfo(int Id, string Code, string TimeZoneId);

    private sealed record ProductInfo(int Id, int TurnaroundMinutes);

    private sealed record Placed(Order Order, int ProductId, int AssetId);

    public async Task<int> AddMissingAsync(int adminId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var withOrders = await db.Orders().Select(o => o.BranchId).Distinct().ToListAsync(ct);
        var branches = await db.Branches()
            .Where(b => b.IsActive && !withOrders.Contains(b.Id))
            .OrderBy(b => b.Code)
            .Select(b => new BranchInfo(b.Id, b.Code, b.TimeZoneId))
            .ToListAsync(ct);
        var customers = await db.Customers().Where(c => c.IsActive).OrderBy(c => c.Id).Select(c => c.Id).ToListAsync(ct);
        var staff = (await db.Users.Where(u => u.HomeBranchId != null).OrderBy(u => u.Id).Select(u => new { u.Id, u.HomeBranchId }).ToListAsync(ct))
            .GroupBy(u => u.HomeBranchId!.Value)
            .ToDictionary(g => g.Key, g => g.First().Id);
        if (customers.Count == 0)
        {
            return 0;
        }

        var added = 0;
        foreach (var branch in branches)
        {
            var products = await (
                from p in db.Products()
                where p.IsActive
                    && db.Assets().Count(a => a.ProductId == p.Id && a.BranchId == branch.Id && a.Status == AssetStatus.InService) >= 2
                orderby p.Sku
                select new ProductInfo(p.Id, p.TurnaroundMinutes)).ToListAsync(ct);
            if (products.Count < 2)
            {
                continue;
            }

            var today = BranchRules.LocalDate(now, branch.TimeZoneId);
            var days = (await calendar.GetAsync(branch.Id, today.AddDays(-(7 * OrderSeedData.HistoryWeeks) - 30), today.AddDays(30), ct) ?? [])
                .Where(d => d.IsOpen)
                .ToDictionary(d => d.Date);
            var place = new Placement(branch, today, days, products, customers, staff.GetValueOrDefault(branch.Id, adminId), now);
            var placed = new List<Placed?>();
            foreach (var seed in OrderSeedData.Orders)
            {
                var order = await AddAsync(place, seed, placed, ct);
                placed.Add(order);
                added += order is null ? 0 : 1;
            }
        }

        return added;
    }

    /// <summary>
    /// The seeded storefront login's one online order (M13), at Auckland, the seed's first branch:
    /// one unit of the first product by SKU that has a unit free and a price, from an hour after
    /// opening on the first open day a week ahead to an hour before closing two open days later. The
    /// login placed it a few hours before the seed runs, and it was confirmed at once, as the shop
    /// does, so it is reserved and can still be cancelled online. Its deposit (M14) was paid through
    /// the fake provider a few minutes later. Added only when the login exists and its customer has
    /// no online order yet.
    /// </summary>
    public async Task<int> AddOnlineOrderAsync(CancellationToken ct)
    {
        var email = PricingSeedData.OnlineCustomer.Email;
        var code = SeedData.Branches[0].Code;
        var login = await db.Users
            .Where(u => u.Email == email && u.Kind == UserKind.Customer && u.CustomerId != null)
            .Select(u => new { u.Id, CustomerId = u.CustomerId!.Value })
            .SingleOrDefaultAsync(ct);
        var branch = await db.Branches()
            .Where(b => b.Code == code && b.IsActive)
            .Select(b => new BranchInfo(b.Id, b.Code, b.TimeZoneId))
            .SingleOrDefaultAsync(ct);
        if (login is null
            || branch is null
            || await db.Orders().AnyAsync(o => o.CustomerId == login.CustomerId && o.Source == OrderSource.Online, ct))
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var today = BranchRules.LocalDate(now, branch.TimeZoneId);
        var openDays = (await calendar.GetAsync(branch.Id, today.AddDays(7), today.AddDays(30), ct) ?? [])
            .Where(d => d.IsOpen)
            .OrderBy(d => d.Date)
            .ToList();
        if (openDays.Count < 3)
        {
            return 0;
        }

        var (pickupDay, returnDay) = (openDays[0], openDays[2]);
        var localPickup = pickupDay.Date.ToDateTime(pickupDay.OpensAt!.Value.AddHours(1));
        var localReturn = returnDay.Date.ToDateTime(returnDay.ClosesAt!.Value.AddHours(-1));
        if (BranchTime.ToInstant(localPickup, branch.TimeZoneId) is not { } pickupAt
            || BranchTime.ToInstant(localReturn, branch.TimeZoneId) is not { } returnAt)
        {
            return 0;
        }

        var products = await db.Products()
            .Where(p => p.IsActive)
            .OrderBy(p => p.Sku)
            .Select(p => new ProductInfo(p.Id, p.TurnaroundMinutes))
            .ToListAsync(ct);
        foreach (var product in products)
        {
            if (await FreeAsync(branch, now, product, pickupAt, returnAt, ct) < 1
                || await pricing.QuoteAsync(
                    new QuoteQuery(branch.Id, localPickup, localReturn, [new QuoteLineRequest(product.Id, 1)], login.CustomerId), ct)
                    is not QuoteResult.Priced priced)
            {
                continue;
            }

            var placedAt = now.AddHours(-3);
            var order = new Order
            {
                Number = OrderNumber.For(branch.Code, await db.NextOrderNumberAsync(ct)),
                BranchId = branch.Id,
                Status = OrderStatus.Quote,
                Source = OrderSource.Online,
                QuoteValidUntil = OrderStateMachine.QuoteValidUntil(BranchRules.LocalDate(placedAt, branch.TimeZoneId)),
            };
            OrderPricing.Reprice(order, priced.Quote, localPickup, localReturn);
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.Created, null, OrderStatus.Quote, placedAt, login.Id, new(Total: OrderPricing.TotalOf(order))));
            db.Add(order);
            await db.SaveChangesAsync(ct);

            var units = await AllocateAsync(order, branch, null, ct);
            order.Status = OrderStatus.Reserved;
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.Confirmed, OrderStatus.Quote, OrderStatus.Reserved, placedAt, login.Id, new(Total: OrderPricing.TotalOf(order), Units: units)));
            await db.SaveChangesAsync(ct);
            await db.Orders()
                .Where(o => o.Id == order.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(o => o.CreatedAt, placedAt).SetProperty(o => o.CreatedBy, login.Id), ct);
            await AddPaidDepositAsync(order, placedAt, login.Id, ct);
            return 1;
        }

        return 0;
    }

    /// <summary>The online order's deposit, paid through the fake provider four minutes after it was placed.</summary>
    private async Task AddPaidDepositAsync(Order order, DateTimeOffset placedAt, int by, CancellationToken ct)
    {
        var amount = DepositRule.For(order.Total);
        if (amount == 0)
        {
            return;
        }

        var paidAt = placedAt.AddMinutes(4);
        var payment = new Payment
        {
            OrderId = order.Id,
            Amount = amount,
            Currency = order.Currency,
            Status = PaymentStatus.Paid,
            Provider = PaymentProvider.Fake,
            SessionId = $"cs_fake_seed{order.Id:D6}",
            PaymentIntentId = $"pi_fake_seed{order.Id:D6}",
            PayBy = placedAt + DepositRule.PayWithin,
            PaidAt = paidAt,
        };
        db.Payments().Add(payment);
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.DepositPaid,
            order.Status,
            order.Status,
            paidAt,
            by,
            new(Reason: "The payment provider confirmed the payment.", Deposit: Money.Of(amount, order.Currency))));
        await db.SaveChangesAsync(ct);
        await db.Payments()
            .Where(p => p.Id == payment.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.CreatedAt, placedAt).SetProperty(p => p.CreatedBy, by), ct);
    }

    /// <summary>
    /// What every order of one branch is placed with. <c>Random</c> is seeded per branch by its
    /// place in the seed's list of branches, which is its ID in a new database, so a run is
    /// repeatable whatever IDs the database hands out: a test database's reset does not set them back.
    /// </summary>
    private sealed record Placement(
        BranchInfo Branch,
        DateOnly Today,
        Dictionary<DateOnly, CalendarDay> OpenDays,
        IReadOnlyList<ProductInfo> Products,
        IReadOnlyList<int> Customers,
        int By,
        DateTimeOffset Now)
    {
        public Randomizer Random { get; } = new(CatalogueSeedData.RandomSeed + 3 + SeedNumber(Branch.Code));
    }

    /// <summary>A branch's place in <see cref="SeedData.Branches"/>, from 1; a branch the seed did not add comes after them.</summary>
    private static int SeedNumber(string code)
    {
        var index = SeedData.Branches.Select(b => b.Code).ToList().IndexOf(code);
        return index >= 0 ? index + 1 : SeedData.Branches.Count + 1;
    }

    private async Task<Placed?> AddAsync(Placement place, OrderSeed seed, List<Placed?> placed, CancellationToken ct)
    {
        var (branch, now, by) = (place.Branch, place.Now, place.By);
        var pickupDate = OpenDay(place, place.Today.AddDays(seed.PickupDay), seed.PickupDay >= 0 ? 1 : -1);
        if (pickupDate is not { } pickupDay)
        {
            return null;
        }

        var returnDate = seed.ReturnDay >= 0
            ? OpenDay(place, Later(place.Today.AddDays(seed.ReturnDay), pickupDay), 1)
            : OpenDay(place, place.Today.AddDays(seed.ReturnDay), -1);
        if (returnDate is not { } returnDay || returnDay < pickupDay)
        {
            return null;
        }

        var localPickup = pickupDay.ToDateTime(place.OpenDays[pickupDay].OpensAt!.Value.AddHours(1));
        var localReturn = returnDay.ToDateTime(place.OpenDays[returnDay].ClosesAt!.Value.AddHours(-1));
        if (localReturn <= localPickup
            || BranchTime.ToInstant(localPickup, branch.TimeZoneId) is not { } pickupAt
            || BranchTime.ToInstant(localReturn, branch.TimeZoneId) is not { } returnAt)
        {
            return null;
        }

        var allocates = seed.Stage is not (SeedOrderStage.Quote or SeedOrderStage.CancelledQuote);
        var preferred = seed.SameUnitAs is { } index ? placed[index] : null;
        var lines = await ChooseLinesAsync(place, seed, preferred, pickupAt, returnAt, allocates, ct);
        if (lines is null)
        {
            return null;
        }

        var customerId = place.Customers[place.Random.Number(0, place.Customers.Count - 1)];
        var quote = await pricing.QuoteAsync(
            new QuoteQuery(branch.Id, localPickup, localReturn, [.. lines.Select(l => new QuoteLineRequest(l.Id, l.Quantity))], customerId), ct);
        if (quote is not QuoteResult.Priced priced)
        {
            return null;
        }

        var createdAt = allocates
            ? Earlier(now.AddHours(-2), pickupAt.AddDays(-5))
            : now.AddDays(-seed.QuoteAgeDays).AddHours(-1);
        var order = new Order
        {
            Number = OrderNumber.For(branch.Code, await db.NextOrderNumberAsync(ct)),
            BranchId = branch.Id,
            Status = OrderStatus.Quote,
            QuoteValidUntil = OrderStateMachine.QuoteValidUntil(BranchRules.LocalDate(createdAt, branch.TimeZoneId)),
            Notes = seed.Notes,
        };
        OrderPricing.Reprice(order, priced.Quote, localPickup, localReturn);
        order.Events.Add(OrderEndpoints.Event(OrderEventType.Created, null, OrderStatus.Quote, createdAt, by, new(Total: OrderPricing.TotalOf(order))));
        db.Add(order);
        await db.SaveChangesAsync(ct);

        var at = createdAt;
        var result = new Placed(order, lines[0].Id, 0);
        if (seed.Stage == SeedOrderStage.CancelledQuote)
        {
            at = Earlier(at.AddDays(1), now.AddMinutes(-10));
            Cancel(order, OrderStatus.Quote, at, by, seed.Reason);
        }

        if (allocates)
        {
            at = at.AddHours(1);
            var units = await AllocateAsync(order, branch, preferred?.AssetId, ct);
            order.Status = OrderStatus.Reserved;
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.Confirmed, OrderStatus.Quote, OrderStatus.Reserved, at, by, new(Total: OrderPricing.TotalOf(order), Units: units)));
            result = result with { AssetId = order.Lines.OrderBy(l => l.Id).First().Assets[0].AssetId };
        }

        if (seed.Stage == SeedOrderStage.CancelledReservation)
        {
            at = Earlier(at.AddDays(1), now.AddMinutes(-10));
            await availability.ReleaseBookingsAsync([.. order.Lines.SelectMany(l => l.Assets).Select(a => a.BookingId)], ct);
            Cancel(order, OrderStatus.Reserved, at, by, seed.Reason);
        }

        if (seed.Stage is SeedOrderStage.OnRent or SeedOrderStage.Returned or SeedOrderStage.Closed)
        {
            at = order.PickupAt.AddMinutes(10);
            CheckOut(order, at, by, await TagsAsync(order, ct));
        }

        if (seed.Stage == SeedOrderStage.OnRent && seed.UnitsBack > 0 && Earlier(at.AddDays(1), now.AddHours(-1)) is var back && back > at)
        {
            await CheckInAsync(order, branch, back, by, null, ct, seed.UnitsBack);
        }

        if (seed.Stage is SeedOrderStage.Returned or SeedOrderStage.Closed)
        {
            var late = order.ReturnAt.AddDays(1);
            at = seed.ReturnedLate && late < now.AddHours(-1) ? late : order.ReturnAt.AddMinutes(-20);
            await CheckInAsync(order, branch, at, by, seed.DamageNote, ct);
        }

        if (seed.Stage == SeedOrderStage.Returned && seed.Money == SeedMoney.DamageCharge)
        {
            AddCharge(order, at.AddHours(1), by);
        }

        if (seed.Stage == SeedOrderStage.Closed)
        {
            await db.SaveChangesAsync(ct);
            var paidAt = Earlier(at.AddHours(2), now.AddMinutes(-20));
            await SettleAsync(order, branch, seed.Money, paidAt, by, ct);
            at = Earlier(at.AddDays(1), now.AddMinutes(-10));
            order.Status = OrderStatus.Closed;
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.Closed, OrderStatus.Returned, OrderStatus.Closed, at, by, new(Total: OrderPricing.TotalOf(order))));
            await IssueInvoiceAsync(order, branch, at, ct);
            if (seed.Credit != SeedCredit.None)
            {
                await CreditAsync(order, branch, seed.Credit, Earlier(at.AddHours(3), now.AddMinutes(-5)), by, ct);
            }

            if (seed.DebitNote)
            {
                await DebitAsync(order, branch, Earlier(at.AddHours(3), now.AddMinutes(-5)), by, ct);
            }
        }

        await db.SaveChangesAsync(ct);

        // The audit columns record when the seed ran; the order was made when its story began.
        await db.Orders()
            .Where(o => o.Id == order.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.CreatedAt, createdAt).SetProperty(o => o.CreatedBy, by), ct);
        return result;
    }

    /// <summary>
    /// A charge of 100.00 before tax, added when the unit came back: for the damage when a unit came
    /// back damaged, otherwise for cleaning.
    /// </summary>
    private void AddCharge(Order order, DateTimeOffset at, int by)
    {
        var unit = order.Lines.SelectMany(l => l.Assets).FirstOrDefault(u => u.ReturnCondition == ReturnCondition.Damaged);
        var (type, description) = unit is null
            ? (ChargeType.Cleaning, "Cleaning of the tracks")
            : (ChargeType.Damage, "Repair of the damage found at check-in");
        const decimal net = 100m;
        var tax = SettlementCalculator.TaxOf(net, order.TaxRate);
        db.OrderCharges().Add(new OrderCharge
        {
            OrderId = order.Id,
            Type = type,
            Description = description,
            AssetId = unit?.AssetId,
            Net = net,
            TaxRate = order.TaxRate,
            Tax = tax,
            Total = net + tax,
        });
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.ChargeAdded, OrderStatus.Returned, OrderStatus.Returned, at, by,
            new(Amount: Money.Of(net + tax, order.Currency), Detail: description)));
    }

    /// <summary>What the customer paid at the branch for a closed order: all of it by card, or 20.00 more in cash, of which 20.00 came back.</summary>
    private async Task SettleAsync(Order order, BranchInfo branch, SeedMoney money, DateTimeOffset at, int by, CancellationToken ct)
    {
        void Add(PaymentKind kind, PaymentMethod method, decimal amount, DateTimeOffset when)
        {
            db.OrderPayments().Add(new OrderPayment { OrderId = order.Id, Kind = kind, Method = method, Amount = amount, At = when, TakenBy = by });
            order.Events.Add(OrderEndpoints.Event(
                kind == PaymentKind.Payment ? OrderEventType.PaymentTaken : OrderEventType.RefundGiven,
                order.Status,
                order.Status,
                when,
                by,
                new(Amount: Money.Of(amount, order.Currency), Detail: method.ToString())));
        }

        var owed = (await SettlementViews.FiguresAsync(db, order, ct)).Balance;
        if (money == SeedMoney.PaidWithRefund)
        {
            Add(PaymentKind.Payment, PaymentMethod.Cash, owed + 20m, at);
            Add(PaymentKind.Refund, PaymentMethod.Cash, 20m, at.AddMinutes(1));
        }
        else
        {
            Add(PaymentKind.Payment, PaymentMethod.Card, owed, at);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The closed order's invoice, issued when it closed, from its saved figures.</summary>
    private async Task IssueInvoiceAsync(Order order, BranchInfo branch, DateTimeOffset at, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        var info = await OrderViews.BranchAsync(db, branch.Id, ct) ?? throw new InvalidOperationException($"Branch {branch.Code} is missing.");
        var figures = await SettlementViews.FiguresAsync(db, order, ct);
        db.Invoices().Add(await invoices.IssueAsync(order, info, figures, 0m, null, at, ct));
    }

    /// <summary>
    /// A credit note (M21) of up to 40.00 off the first line of the hire, for a day the customer
    /// could not use the unit, with the money given back by card or still owed.
    /// </summary>
    private async Task CreditAsync(Order order, BranchInfo branch, SeedCredit credit, DateTimeOffset at, int by, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        var invoice = await db.Invoices().SingleAsync(i => i.OrderId == order.Id, ct);
        var regionId = await db.Branches().Where(b => b.Id == branch.Id).Select(b => b.RegionId).SingleAsync(ct);
        var amount = Math.Min(40m, order.Lines.OrderBy(l => l.Id).First().Net);
        var (note, problems) = await creditNotes.IssueAsync(
            invoice, regionId, [new CreditRequest(CreditLineKind.Hire, 0, amount)], "The unit could not be used for part of a day", by, at, ct);
        if (note is null)
        {
            throw new InvalidOperationException($"The seeded credit note was refused: {string.Join(' ', problems.Select(p => p.Message))}");
        }

        db.CreditNotes().Add(note);
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.CreditNoteIssued, OrderStatus.Closed, OrderStatus.Closed, at, by,
            new(Amount: Money.Of(note.Total, order.Currency), Reason: note.Reason, Detail: note.Number)));
        if (credit == SeedCredit.Reversed)
        {
            await db.SaveChangesAsync(ct);
            var reversal = await debitNotes.ReverseAsync(invoice, note, regionId, "Credited the wrong order", by, at.AddMinutes(1), ct);
            db.DebitNotes().Add(reversal);
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.CreditNoteReversed, OrderStatus.Closed, OrderStatus.Closed, at.AddMinutes(1), by,
                new(Amount: Money.Of(reversal.Total, order.Currency), Reason: reversal.Reason, Detail: reversal.Number)));
        }

        if (credit == SeedCredit.Refunded)
        {
            db.OrderPayments().Add(new OrderPayment
            {
                OrderId = order.Id, Kind = PaymentKind.Refund, Method = PaymentMethod.Card, Amount = note.Total, At = at.AddMinutes(1), TakenBy = by,
            });
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.RefundGiven, OrderStatus.Closed, OrderStatus.Closed, at.AddMinutes(1), by,
                new(Amount: Money.Of(note.Total, order.Currency), Detail: nameof(PaymentMethod.Card))));
        }
    }

    /// <summary>A debit note (M22) for cleaning found after the order closed, paid by card.</summary>
    private async Task DebitAsync(Order order, BranchInfo branch, DateTimeOffset at, int by, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        var invoice = await db.Invoices().SingleAsync(i => i.OrderId == order.Id, ct);
        var regionId = await db.Branches().Where(b => b.Id == branch.Id).Select(b => b.RegionId).SingleAsync(ct);
        var note = await debitNotes.IssueAsync(
            invoice, regionId, new DebitNoteRequest("Cleaning found after the return", [new(ChargeType.Cleaning, "Cleaning of the bucket", 25m)]), by, at, ct);
        db.DebitNotes().Add(note);
        db.OrderPayments().Add(new OrderPayment
        {
            OrderId = order.Id, Kind = PaymentKind.Payment, Method = PaymentMethod.Card, Amount = note.Total, At = at.AddMinutes(1), TakenBy = by,
        });
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.DebitNoteIssued, OrderStatus.Closed, OrderStatus.Closed, at, by,
            new(Amount: Money.Of(note.Total, order.Currency), Reason: note.Reason, Detail: note.Number)));
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.PaymentTaken, OrderStatus.Closed, OrderStatus.Closed, at.AddMinutes(1), by,
            new(Amount: Money.Of(note.Total, order.Currency), Detail: nameof(PaymentMethod.Card))));
    }

    /// <summary>
    /// The seed's number of products, different ones, each with enough units free for the period
    /// when the order will hold units. An order that prefers another's unit takes that product.
    /// </summary>
    private async Task<List<(int Id, int Quantity)>?> ChooseLinesAsync(
        Placement place, OrderSeed seed, Placed? preferred, DateTimeOffset pickupAt, DateTimeOffset returnAt, bool allocates, CancellationToken ct)
    {
        if (preferred is not null)
        {
            return [(preferred.ProductId, seed.Quantity)];
        }

        var lines = new List<(int Id, int Quantity)>();
        var start = place.Random.Number(0, place.Products.Count - 1);
        for (var i = 0; i < place.Products.Count && lines.Count < seed.Lines; i++)
        {
            var product = place.Products[(start + i) % place.Products.Count];
            if (!allocates || await FreeAsync(place.Branch, place.Now, product, pickupAt, returnAt, ct) >= seed.Quantity)
            {
                lines.Add((product.Id, seed.Quantity));
            }
        }

        return lines.Count == seed.Lines ? lines : null;
    }

    private async Task<int> FreeAsync(
        BranchInfo branch, DateTimeOffset now, ProductInfo product, DateTimeOffset pickupAt, DateTimeOffset returnAt, CancellationToken ct)
    {
        var blockedUntil = BookingOverlap.BlockedUntil(returnAt, product.TurnaroundMinutes);
        var ids = await db.Assets()
            .Where(a => a.ProductId == product.Id && a.BranchId == branch.Id && a.Status == AssetStatus.InService)
            .Select(a => a.Id)
            .ToListAsync(ct);
        var busy = await db.Bookings()
            .Live(now)
            .Overlapping(pickupAt, blockedUntil)
            .Where(b => ids.Contains(b.AssetId))
            .Select(b => b.AssetId)
            .Distinct()
            .CountAsync(ct);
        return ids.Count - busy;
    }

    private async Task<IReadOnlyList<string>> AllocateAsync(Order order, BranchInfo branch, int? preferredAsset, CancellationToken ct)
    {
        var tags = new List<string>();
        foreach (var line in order.Lines.OrderBy(l => l.Id))
        {
            var result = await availability.AllocateAsync(
                new AllocationRequest(branch.Id, line.ProductId, line.Quantity, order.PickupAt, order.ReturnAt)
                {
                    Preferred = preferredAsset is { } asset ? [asset] : [],
                    OrderLineId = line.Id,
                },
                BookingKind.Order,
                ct);
            if (result is not AllocationResult.Allocated allocated)
            {
                throw new InvalidOperationException($"Seeding {order.Number}: units were free a moment ago.");
            }

            line.Assets.AddRange(allocated.Assets.Select(a => new OrderLineAsset { AssetId = a.AssetId, BookingId = a.BookingId }));
            tags.AddRange(allocated.Assets.Select(a => a.AssetTag));
        }

        return [.. tags.Order(StringComparer.Ordinal)];
    }

    private static void CheckOut(Order order, DateTimeOffset at, int by, IReadOnlyList<string> tags)
    {
        foreach (var unit in order.Lines.SelectMany(l => l.Assets))
        {
            unit.PickedUpAt = at;
        }

        order.ActualPickupAt = at;
        order.Status = OrderStatus.OnRent;
        order.Events.Add(OrderEndpoints.Event(OrderEventType.CheckedOut, OrderStatus.Reserved, OrderStatus.OnRent, at, by, new(Units: tags)));
    }

    /// <summary>
    /// As check-in does: takes back the first <paramref name="count"/> units still out, or all of
    /// them, prices each unit to its own return with the snapshot and ends their bookings; the
    /// order is returned with its last units. With a note, the first unit that has nothing else
    /// booked comes back damaged, so its repair strands no booking.
    /// </summary>
    private async Task CheckInAsync(
        Order order, BranchInfo branch, DateTimeOffset at, int by, string? damageNote, CancellationToken ct, int? count = null)
    {
        var stillOut = order.Lines.OrderBy(l => l.Id).SelectMany(l => l.Assets).Where(u => u.ReturnedAt is null).ToList();
        var units = count is { } n ? stillOut.Take(n).ToList() : stillOut;
        var to = units.Count < stillOut.Count ? OrderStatus.OnRent : OrderStatus.Returned;
        OrderLineAsset? damaged = null;
        foreach (var unit in damageNote is null ? [] : units)
        {
            if (!await db.Bookings().Live(time.GetUtcNow()).AnyAsync(b => b.AssetId == unit.AssetId && b.Id != unit.BookingId && b.BlockedUntil > at, ct))
            {
                damaged = unit;
                break;
            }
        }

        foreach (var unit in units)
        {
            unit.ReturnedAt = at;
            unit.ReturnCondition = unit == damaged ? ReturnCondition.Damaged : ReturnCondition.Good;
            unit.ReturnNote = unit == damaged ? damageNote : null;
        }

        if (to == OrderStatus.Returned)
        {
            order.ActualReturnAt = at;
        }

        order.Status = to;
        OrderPricing.PriceByReturn(order, branch.TimeZoneId, at);
        await availability.EndBookingsAsync([.. units.Select(u => u.BookingId)], at, ct);

        IReadOnlyList<string>? damagedTags = null;
        if (damaged is not null)
        {
            var asset = await db.Assets().SingleAsync(a => a.Id == damaged.AssetId, ct);
            db.AssetStatusChanges().Add(new AssetStatusChange
            {
                AssetId = asset.Id,
                FromStatus = asset.Status,
                ToStatus = AssetStatus.UnderRepair,
                Reason = $"Returned damaged on {order.Number}: {damageNote}",
                At = at,
                By = by,
            });
            asset.Status = AssetStatus.UnderRepair;
            db.Repairs().Add(new Repair
            {
                AssetId = asset.Id,
                OrderId = order.Id,
                Description = $"Returned damaged on {order.Number}: {damageNote}",
                OpenedAt = at,
                OpenedBy = by,
                Status = RepairStatus.Open,
            });
            damagedTags = [asset.AssetTag];
        }

        var ids = units.Select(u => u.AssetId).ToList();
        var tags = (await db.Assets().Where(a => ids.Contains(a.Id)).Select(a => a.AssetTag).ToListAsync(ct)).Order(StringComparer.Ordinal).ToList();
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.CheckedIn, OrderStatus.OnRent, to, at, by, new(Total: OrderPricing.TotalOf(order), Units: tags, Damaged: damagedTags)));
    }

    private static void Cancel(Order order, OrderStatus from, DateTimeOffset at, int by, string? reason)
    {
        order.Status = OrderStatus.Cancelled;
        order.Events.Add(OrderEndpoints.Event(OrderEventType.Cancelled, from, OrderStatus.Cancelled, at, by, new(Reason: reason)));
    }

    private async Task<IReadOnlyList<string>> TagsAsync(Order order, CancellationToken ct)
    {
        var ids = order.Lines.SelectMany(l => l.Assets).Select(a => a.AssetId).ToList();
        return await db.Assets().Where(a => ids.Contains(a.Id)).OrderBy(a => a.AssetTag).Select(a => a.AssetTag).ToListAsync(ct);
    }

    /// <summary>The first open day from <paramref name="date"/> in the direction of <paramref name="step"/>, within the calendar read.</summary>
    private static DateOnly? OpenDay(Placement place, DateOnly date, int step)
    {
        for (var i = 0; i < 14; i++, date = date.AddDays(step))
        {
            if (place.OpenDays.ContainsKey(date))
            {
                return date;
            }
        }

        return null;
    }

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

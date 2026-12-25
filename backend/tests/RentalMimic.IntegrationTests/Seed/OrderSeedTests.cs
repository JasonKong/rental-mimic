using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.Api.Seed;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Seed;

/// <summary>The seeded orders (M5-7, M13). The test clock is Monday 1 March 2027, 22:00 in Auckland.</summary>
public sealed class OrderSeedTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Every_branch_gets_orders_in_every_status()
    {
        await SeedAsync();

        var counts = await Api.QueryAsync(db => (
            from o in db.Set<Order>()
            join b in db.Set<Branch>() on o.BranchId equals b.Id
            where o.Source == OrderSource.BackOffice
            group o by new { b.Code, o.Status } into g
            select new { g.Key.Code, g.Key.Status, Count = g.Count() }).ToListAsync(Ct));

        Assert.Equal(7, counts.Select(c => c.Code).Distinct().Count());
        Assert.All(counts.GroupBy(c => c.Code), branch => Assert.Equal(
            [(OrderStatus.Quote, 2), (OrderStatus.Reserved, 3), (OrderStatus.OnRent, 2), (OrderStatus.Returned, 1), (OrderStatus.Closed, 2 + OrderSeedData.HistoryWeeks), (OrderStatus.Cancelled, 2)],
            branch.OrderBy(c => c.Status).Select(c => (c.Status, c.Count))));
    }

    [Fact]
    public async Task Each_of_the_ten_weeks_before_the_seed_has_a_closed_order_at_every_branch()
    {
        var closed = await Api.QueryAsync(db => db.Set<Order>().AsNoTracking().Where(o => o.Status == OrderStatus.Closed).ToListAsync(Ct));

        Assert.All(closed.GroupBy(o => o.BranchId), branch =>
        {
            var weeks = branch.Select(o => (int)Math.Floor((Api.Time.GetUtcNow() - o.ReturnAt).TotalDays / 7)).Distinct().Count();
            Assert.True(weeks >= OrderSeedData.HistoryWeeks, $"branch {branch.Key} has closed orders in {weeks} different weeks");
        });
    }

    [Fact]
    public async Task Closed_orders_are_paid_and_invoiced_and_the_returned_one_has_a_damage_charge()
    {
        await SeedAsync();

        var invoices = await Api.QueryAsync(db => db.Set<Invoice>().AsNoTracking().OrderBy(i => i.Id).ToListAsync(Ct));
        var closed = await Api.QueryAsync(db => db.Set<Order>().AsNoTracking().Where(o => o.Status == OrderStatus.Closed).ToListAsync(Ct));
        var charges = await Api.QueryAsync(db => db.Set<OrderCharge>().AsNoTracking().ToListAsync(Ct));
        var returned = await Api.QueryAsync(db => db.Set<Order>().AsNoTracking().Where(o => o.Status == OrderStatus.Returned && o.Source == OrderSource.BackOffice).ToListAsync(Ct));
        var refunds = await Api.QueryAsync(db => db.Set<OrderPayment>().AsNoTracking().Where(p => p.Kind == PaymentKind.Refund).ToListAsync(Ct));

        // Every closed order has an invoice that adds up, numbered without gaps in its region.
        Assert.Equal(closed.Select(o => o.Number).Order(), invoices.Select(i => i.OrderNumber).Order());
        Assert.All(invoices, i => Assert.Equal(0m, i.Total - i.DepositApplied - i.PaidAtBranch + i.RefundedAtBranch - i.WrittenOff));
        Assert.All(invoices.GroupBy(i => i.Number[..i.Number.IndexOf('-', StringComparison.Ordinal)]), region =>
            Assert.Equal(Enumerable.Range(1, region.Count()).Select(n => $"{region.Key}-INV-{n:D6}"), region.Select(i => i.Number).Order()));
        // A branch: the one overpaid in the first batch, weeks 4 and 8 of the history (every fourth), and one credit note's.
        Assert.Equal(7 * 4, refunds.Count);

        // Two closed orders a branch have a credit note (M21): one's money is back, the other's is still owed.
        // A third has one that a debit note took back, and another order a debit note of its own (M22).
        var debits = await Api.QueryAsync(db => db.Set<DebitNote>().AsNoTracking().ToListAsync(Ct));
        Assert.Equal((7, 7), (debits.Count(d => d.ReversesCreditNoteId is not null), debits.Count(d => d.ReversesCreditNoteId is null)));
        var reversed = debits.Select(d => d.ReversesCreditNoteId).ToHashSet();
        var notes = (await Api.QueryAsync(db => db.Set<CreditNote>().AsNoTracking().ToListAsync(Ct))).Where(n => !reversed.Contains(n.Id)).ToList();
        Assert.All(notes.GroupBy(n => closed.Single(o => o.Id == n.OrderId).BranchId), branch =>
            Assert.Equal([false, true], branch.Select(n => refunds.Any(r => r.OrderId == n.OrderId && r.Amount == n.Total)).Order()));
        Assert.Equal(7 * 2, notes.Count);

        // One returned order per branch has a charge, still to be paid: for the damage, or for cleaning when no unit could be sent for repair.
        Assert.Equal(7, charges.Count);
        Assert.All(charges, c => Assert.Equal(100m, c.Net));
        Assert.Contains(charges, c => c.Type == ChargeType.Damage && c.AssetId is not null);
        Assert.Equal(returned.Select(o => o.Id).Order(), charges.Select(c => c.OrderId).Order());
    }

    [Fact]
    public async Task Seeded_orders_follow_the_APIs_rules()
    {
        await SeedAsync();
        var now = Api.Time.GetUtcNow();
        var orders = await Api.QueryAsync(db => db.Set<Order>().AsNoTracking()
            .Include(o => o.Lines).ThenInclude(l => l.Assets).Include(o => o.Events).AsSplitQuery().ToListAsync(Ct));
        var zones = await Api.QueryAsync(db => db.Set<Branch>().ToDictionaryAsync(b => b.Id, b => TimeZoneInfo.FindSystemTimeZoneById(b.TimeZoneId), Ct));
        var bookings = await Api.QueryAsync(db => db.Set<Booking>().AsNoTracking().ToDictionaryAsync(b => b.Id, Ct));
        var users = await Api.QueryAsync(db => db.Users.Select(u => u.Id).ToListAsync(Ct));
        await using var scope = Api.Services.CreateAsyncScope();
        var calendar = scope.ServiceProvider.GetRequiredService<IBranchCalendar>();

        Assert.Equal(7 * OrderSeedData.Orders.Count + 1, orders.Count);
        foreach (var order in orders)
        {
            var zone = zones[order.BranchId];
            DateTime Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, zone).DateTime;

            // The planned period is in opening hours on open days.
            foreach (var (local, isReturn) in new[] { (Local(order.PickupAt), false), (Local(order.ReturnAt), true) })
            {
                var day = Assert.Single((await calendar.GetAsync(order.BranchId, DateOnly.FromDateTime(local), DateOnly.FromDateTime(local), Ct))!);
                Assert.True(day.IsOpen, $"{order.Number} on a closed day");
                var time = TimeOnly.FromDateTime(local);
                Assert.True(time >= day.OpensAt && (isReturn ? time <= day.ClosesAt : time < day.ClosesAt), $"{order.Number} out of hours");
            }

            Assert.Equal((DateOnly.FromDateTime(Local(order.PickupAt)), DateOnly.FromDateTime(Local(order.ReturnAt))), (order.PickupDate, order.ReturnDate));

            // The amounts are what the snapshot gives for the period charged: once a unit is back
            // (M8), each unit from the actual pickup to its own return, and the planned return for
            // those still out; before, the planned period.
            var anyBack = order.Lines.Any(l => l.Assets.Any(u => u.ReturnedAt is not null));
            var charged = anyBack ? (Local(order.ActualPickupAt!.Value), Local(order.ActualReturnAt ?? order.ReturnAt)) : (Local(order.PickupAt), Local(order.ReturnAt));
            var priced = PriceCalculator.Calculate(new PricingInput(
                charged.Item1,
                charged.Item2,
                [
                    .. order.Lines.Select(l => new PricingLine(
                        l.ProductId,
                        l.Quantity,
                        JsonSerializer.Deserialize<ProductRateCard>(l.RatesSnapshot, JsonSerializerOptions.Web)!,
                        anyBack ? [.. l.Assets.GroupBy(u => u.ReturnedAt ?? order.ReturnAt).Select(g => new PricingPart(g.Count(), Local(g.Key)))] : null)),
                ],
                order.DiscountPercent,
                order.TaxRate));
            Assert.Equal((priced.Gross, priced.Discount, priced.Subtotal, priced.Tax, priced.Total), (order.Gross, order.Discount, order.Subtotal, order.Tax, order.Total));

            // The events tell the order's story in time order, by real users.
            var events = order.Events.OrderBy(e => e.Id).ToList();
            Assert.Equal((OrderEventType.Created, (OrderStatus?)null), (events[0].Type, events[0].FromStatus));
            Assert.Equal(order.Status, events[^1].ToStatus);
            Assert.Equal(order.CreatedAt, events[0].At);
            Assert.Equal(events.Select(e => e.At).Order(), events.Select(e => e.At));
            Assert.All(events, e => Assert.True(e.At <= now && users.Contains(e.By)));

            // Units are held while the order needs them, and the bookings end at the actual return.
            var units = order.Lines.SelectMany(l => l.Assets).ToList();
            switch (order.Status)
            {
                case OrderStatus.Quote:
                    Assert.Empty(units);
                    Assert.True(order.QuoteValidUntil >= DateOnly.FromDateTime(Local(now)), $"{order.Number} expired");
                    break;
                case OrderStatus.Cancelled:
                    Assert.All(units, u => Assert.Equal(BookingStatus.Released, bookings[u.BookingId].Status));
                    break;
                default:
                    Assert.All(order.Lines, l => Assert.Equal(l.Quantity, l.Assets.Count));
                    Assert.All(order.Lines, l => Assert.All(l.Assets, u =>
                        Assert.Equal((BookingKind.Order, BookingStatus.Active, (int?)l.Id), (bookings[u.BookingId].Kind, bookings[u.BookingId].Status, bookings[u.BookingId].OrderLineId))));
                    break;
            }

            if (order.Status is OrderStatus.OnRent or OrderStatus.Returned or OrderStatus.Closed)
            {
                Assert.True(order.ActualPickupAt < now);
                Assert.All(units, u => Assert.Equal(order.ActualPickupAt, u.PickedUpAt));
            }

            if (order.Status is OrderStatus.Returned or OrderStatus.Closed)
            {
                Assert.True(order.ActualReturnAt < now);
                Assert.All(units, u => Assert.Equal((order.ActualReturnAt, order.ActualReturnAt!.Value), (u.ReturnedAt, bookings[u.BookingId].EndAt)));
            }
            else
            {
                // A unit back on an order on rent (M8): its booking ended at its return; the others run to the planned return.
                Assert.All(units, u => Assert.Equal(u.ReturnedAt ?? order.ReturnAt, bookings[u.BookingId].EndAt));
            }
        }

        // No unit is booked twice.
        var live = bookings.Values.Where(b => b.Status == BookingStatus.Active).ToList();
        Assert.DoesNotContain(live, a => live.Any(b => b.Id != a.Id && b.AssetId == a.AssetId && a.StartAt < b.BlockedUntil && b.StartAt < a.BlockedUntil));

        // Every order reads through the API.
        using var admin = await SignedInClientAsync(SeedData.AdminEmail);
        foreach (var order in orders)
        {
            await (await admin.GetAsync(new Uri($"/api/orders/{order.Id}", UriKind.Relative), Ct)).ReadOkJsonAsync<OrderResponse>();
        }
    }

    [Fact]
    public async Task The_seeded_storefront_login_has_one_reserved_online_order_with_its_deposit_paid_that_it_can_still_cancel()
    {
        await SeedAsync();
        var again = await SeedAsync();
        var email = PricingSeedData.OnlineCustomer.Email!;
        using var shop = await Api.SignedInShopClientAsync(email);

        var stored = await Api.QueryAsync(db => db.Set<Order>().Include(o => o.Events).SingleAsync(o => o.Source == OrderSource.Online, Ct));
        // The customer's orders at the counter show too: the seed gives some to every customer.
        var summary = Assert.Single(
            await (await shop.GetAsync(new Uri("/api/shop/orders", UriKind.Relative), Ct)).ReadOkJsonAsync<List<ShopOrderSummary>>(),
            o => o.Number == stored.Number);
        var order = await (await shop.GetAsync(new Uri($"/api/shop/orders/{summary.Number}", UriKind.Relative), Ct))
            .ReadOkJsonAsync<ShopOrderResponse>();

        Assert.Equal(0, again.Orders);
        Assert.Equal((OrderStatus.Reserved, "auckland", 1), (summary.Status, summary.Branch.Slug, summary.Units));
        // A week ahead: Monday 8 March, an hour after opening, to Wednesday 10 March, an hour before closing.
        Assert.Equal(
            (new DateTimeOffset(2027, 3, 8, 7, 30, 0, TimeSpan.FromHours(13)), new DateTimeOffset(2027, 3, 10, 16, 30, 0, TimeSpan.FromHours(13))),
            (order.PickupAt, order.ReturnAt));
        Assert.True(order.CanCancel);
        Assert.True(order.DiscountPercent > 0);
        var loginId = await Api.QueryAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));
        Assert.Equal(
            [(OrderEventType.Created, loginId), (OrderEventType.Confirmed, loginId), (OrderEventType.DepositPaid, loginId)],
            stored.Events.OrderBy(e => e.Id).Select(e => (e.Type, e.By)));

        // Its deposit (M14) was paid through the fake provider four minutes after it was placed.
        var deposit = Assert.IsType<DepositResponse>(order.Deposit);
        var payment = await Api.QueryAsync(db => db.Payments().SingleAsync(Ct));
        Assert.Equal(
            (PaymentStatus.Paid, PaymentProvider.Fake, (int?)loginId, Money.Of(DepositRule.For(stored.Total), Currency.NZD)),
            (deposit.Status, payment.Provider, payment.CreatedBy, deposit.Amount));
        Assert.Equal(payment.CreatedAt.AddMinutes(4), payment.PaidAt);
        Assert.Null(deposit.CheckoutUrl);
    }

    [Fact]
    public async Task The_board_has_something_to_show()
    {
        await SeedAsync();
        var auckland = await Api.QueryAsync(db => db.Set<Branch>().Where(b => b.Code == "AKL01").Select(b => b.Id).SingleAsync(Ct));
        using var staff = await SignedInClientAsync("akl.staff@example.test");

        var board = await (await staff.GetAsync(new Uri($"/api/branches/{auckland}/board", UriKind.Relative), Ct)).ReadOkJsonAsync<BranchBoard>();

        Assert.Equal(new DateOnly(2027, 3, 1), board.Date);
        Assert.Single(board.Pickups);
        Assert.Single(board.Overdue);
        Assert.Single(board.ExpiringQuotes);
        var conflict = Assert.Single(board.Conflicts);
        Assert.Equal((BoardConflictKind.Overdue, board.Overdue[0].Id), (conflict.Kind, conflict.OrderId));
        Assert.Equal(new DateOnly(2027, 3, 2), DateOnly.FromDateTime(conflict.Next!.StartAt.DateTime));
    }

    private async Task<SeedResult> SeedAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var seeder = ActivatorUtilities.CreateInstance<DevSeeder>(scope.ServiceProvider);
        return await seeder.SeedAsync(TestUsers.Password, Ct);
    }
}

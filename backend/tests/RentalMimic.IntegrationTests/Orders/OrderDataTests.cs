using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>The order tables keep their own rules, whatever code writes to them.</summary>
public sealed class OrderDataTests(ApiFactory api) : ApiTest(api)
{
    private static readonly DateTimeOffset Pickup = new(2027, 3, 2, 8, 0, 0, TimeSpan.FromHours(13));

    private const string Rates = """{"halfDayRate":null,"dayRate":180,"weekRate":720,"monthRate":2160,"minimumCharge":0}""";

    private int _numbers;

    private const string Breakdown = """{"units":[{"unit":"Day","count":1,"rate":180}],"rentalCharge":180,"minimumChargeApplied":false}""";

    [Fact]
    public async Task Order_numbers_come_from_a_sequence_and_carry_the_branch_code()
    {
        await Api.CreateWorldAsync();

        var first = await NextNumberAsync();
        var second = await NextNumberAsync();

        Assert.Equal(first + 1, second);
        Assert.Equal("AKL01-000123", OrderNumber.For("AKL01", 123));
        Assert.Equal("AKL01-1234567", OrderNumber.For("AKL01", 1_234_567));
    }

    [Fact]
    public async Task An_order_keeps_its_lines_units_and_who_made_it()
    {
        var (order, asset, booking) = await OnRentOrderAsync();

        var saved = await Api.QueryAsync(db => db.Set<Order>()
            .Include(o => o.Lines).ThenInclude(l => l.Assets)
            .AsSplitQuery()
            .SingleAsync(o => o.Id == order.Id, Ct));

        Assert.Equal((OrderStatus.OnRent, Currency.NZD, 207.00m), (saved.Status, saved.Currency, saved.Total));
        var line = Assert.Single(saved.Lines);
        Assert.Equal((1, 180.00m, Rates), (line.Quantity, line.Net, line.RatesSnapshot));
        var unit = Assert.Single(line.Assets);
        Assert.Equal((asset.Id, booking.Id, Pickup), (unit.AssetId, unit.BookingId, unit.PickedUpAt));
        Assert.Equal(Api.Time.GetUtcNow(), saved.CreatedAt);
        Assert.NotEmpty(saved.RowVersion);
    }

    public static TheoryData<string, Action<Order>> BrokenOrders() => new()
    {
        { "CK_Orders_Period", o => o.ReturnAt = o.PickupAt },
        { "CK_Orders_Period", o => o.ReturnDate = o.PickupDate.AddDays(-1) },
        { "CK_Orders_Actuals", o => o.ActualPickupAt = null },
        { "CK_Orders_Actuals", o => o.ActualReturnAt = o.ActualPickupAt },
        { "CK_Orders_Actuals", o => o.Status = OrderStatus.Returned },
        { "CK_Orders_Actuals", o => (o.Status, o.ActualReturnAt) = (OrderStatus.Returned, o.ActualPickupAt!.Value.AddMinutes(-1)) },
        { "CK_Orders_Actuals", o => o.Status = OrderStatus.Reserved },
        { "CK_Orders_Totals", o => o.Total += 0.01m },
        { "CK_Orders_Totals", o => o.Subtotal += 0.01m },
        { "CK_Orders_Totals", o => o.Discount = o.Gross + 1 },
        { "CK_Orders_Rates", o => o.DiscountPercent = 100.01m },
        { "CK_Orders_Source", o => o.Source = (OrderSource)7 },
    };

    [Theory]
    [MemberData(nameof(BrokenOrders))]
    public async Task The_database_refuses_an_order_that_breaks_a_rule(string constraint, Action<Order> breakIt)
    {
        var world = await Api.CreateWorldAsync();
        var (product, priceList) = await ProductAndListAsync(world);
        var customer = await Api.CreateWalkInAsync("Ana Lee");
        var order = OnRent(world.Auckland, customer.Id, priceList, product);
        order.Lines.Single().Assets.Clear();
        breakIt(order);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(order));

        Assert.Contains(constraint, error.InnerException?.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, Action<OrderLine>> BrokenLines() => new()
    {
        { "CK_OrderLines_Quantity", l => l.Quantity = 0 },
        { "CK_OrderLines_Quantity", l => l.Quantity = 21 },
        { "CK_OrderLines_Amounts", l => l.Net -= 0.01m },
        { "CK_OrderLines_Time", l => l.IsHalfDay = true },
        { "CK_OrderLines_Time", l => l.ChargeableDays = 0 },
        { "CK_OrderLines_Json", l => l.RatesSnapshot = "180.00" },
        { "CK_OrderLines_Json", l => l.Breakdown = "not json" },
    };

    [Theory]
    [MemberData(nameof(BrokenLines))]
    public async Task The_database_refuses_a_line_that_breaks_a_rule(string constraint, Action<OrderLine> breakIt)
    {
        var world = await Api.CreateWorldAsync();
        var (product, priceList) = await ProductAndListAsync(world);
        var customer = await Api.CreateWalkInAsync("Ana Lee");
        var order = OnRent(world.Auckland, customer.Id, priceList, product);
        var line = order.Lines.Single();
        line.Assets.Clear();
        breakIt(line);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(order));

        Assert.Contains(constraint, error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OrderSource.BackOffice)]
    [InlineData(OrderSource.Online)]
    public async Task An_order_keeps_where_it_was_placed(OrderSource source)
    {
        var world = await Api.CreateWorldAsync();
        var (product, priceList) = await ProductAndListAsync(world);
        var customer = await Api.CreateWalkInAsync("Ana Lee");
        var order = OnRent(world.Auckland, customer.Id, priceList, product);
        order.Lines.Single().Assets.Clear();
        order.Source = source;
        await Api.SaveAsync(order);

        Assert.Equal(source, await Api.QueryAsync(db => db.Set<Order>().Where(o => o.Id == order.Id).Select(o => o.Source).SingleAsync(Ct)));
    }

    [Fact]
    public async Task An_order_lists_each_product_once()
    {
        var world = await Api.CreateWorldAsync();
        var (product, priceList) = await ProductAndListAsync(world);
        var customer = await Api.CreateWalkInAsync("Ana Lee");
        var order = OnRent(world.Auckland, customer.Id, priceList, product);
        order.Lines.Single().Assets.Clear();
        order.Lines.Add(Line(product, priceList));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(order));

        Assert.Contains("IX_OrderLines_OrderId_ProductId", error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true, "Good")]
    [InlineData(true, false, "Good")]
    [InlineData(true, true, null)]
    public async Task A_returned_unit_was_picked_up_and_has_a_condition(bool pickedUp, bool returned, string? condition)
    {
        var (order, _, _) = await OnRentOrderAsync();

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.QueryAsync(async db =>
        {
            var unit = await db.Set<OrderLineAsset>().SingleAsync(u => u.OrderLineId == order.Lines[0].Id, Ct);
            unit.PickedUpAt = pickedUp ? Pickup : null;
            unit.ReturnedAt = returned ? Pickup.AddDays(1) : null;
            unit.ReturnCondition = condition is null ? null : Enum.Parse<ReturnCondition>(condition);
            return await db.SaveChangesAsync(Ct);
        }));

        Assert.Contains("CK_OrderLineAssets_Return", error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_booking_belongs_to_one_order_unit()
    {
        var (order, asset, booking) = await OnRentOrderAsync();
        var second = OnRent(await BranchAsync(order.BranchId), order.CustomerId, order.PriceListId, await ProductAsync(asset.ProductId));
        second.Lines.Single().Assets.Single().AssetId = asset.Id;
        second.Lines.Single().Assets.Single().BookingId = booking.Id;

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(second));

        Assert.Contains("IX_OrderLineAssets_BookingId", error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Events_are_kept_and_cannot_be_changed_or_deleted()
    {
        var (order, _, _) = await OnRentOrderAsync();
        var userId = await Api.QueryAsync(db => db.Users.Select(u => u.Id).FirstAsync(Ct));
        var created = new OrderEvent
        {
            OrderId = order.Id,
            Type = OrderEventType.Created,
            ToStatus = OrderStatus.Quote,
            At = Api.Time.GetUtcNow(),
            By = userId,
            Data = """{"total":"207.00"}""",
        };
        await Api.SaveAsync(created);

        var changed = await Assert.ThrowsAsync<InvalidOperationException>(() => Api.QueryAsync(async db =>
        {
            var stored = await db.Set<OrderEvent>().SingleAsync(e => e.Id == created.Id, Ct);
            db.Entry(stored).Property(e => e.Data).CurrentValue = """{"total":"0.00"}""";
            return await db.SaveChangesAsync(Ct);
        }));
        var deleted = await Assert.ThrowsAsync<InvalidOperationException>(() => Api.QueryAsync(async db =>
        {
            db.Remove(await db.Set<OrderEvent>().SingleAsync(e => e.Id == created.Id, Ct));
            return await db.SaveChangesAsync(Ct);
        }));

        Assert.Equal("OrderEvent records are insert only; they are never changed or deleted.", changed.Message);
        Assert.Equal(changed.Message, deleted.Message);
        var stored = await Api.QueryAsync(db => db.Set<OrderEvent>().SingleAsync(e => e.Id == created.Id, Ct));
        Assert.Equal("""{"total":"207.00"}""", stored.Data);
    }

    [Fact]
    public async Task The_database_refuses_an_event_with_data_that_is_not_json()
    {
        var (order, _, _) = await OnRentOrderAsync();
        var userId = await Api.QueryAsync(db => db.Users.Select(u => u.Id).FirstAsync(Ct));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(new OrderEvent
        {
            OrderId = order.Id, Type = OrderEventType.Created, ToStatus = OrderStatus.Quote, At = Pickup, By = userId, Data = "total",
        }));

        Assert.Contains("CK_OrderEvents_Data", error.InnerException?.Message, StringComparison.Ordinal);
    }

    private async Task<long> NextNumberAsync() =>
        (await Api.QueryAsync(db => db.Database.SqlQueryRaw<long>("SELECT NEXT VALUE FOR [OrderNumbers] AS [Value]").ToListAsync(Ct))).Single();

    private Task<Branch> BranchAsync(int id) => Api.QueryAsync(db => db.Set<Branch>().SingleAsync(b => b.Id == id, Ct));

    private Task<Product> ProductAsync(int id) => Api.QueryAsync(db => db.Set<Product>().SingleAsync(p => p.Id == id, Ct));

    private async Task<(Product Product, int PriceListId)> ProductAndListAsync(World world)
    {
        var category = await Api.CreateCategoryAsync("Excavators");
        var product = await Api.CreateProductAsync(category, "EXC-17", "1.7 t mini excavator");
        var list = await Api.CreatePriceListAsync("North 2027", world.North, new DateOnly(2027, 1, 1), rates: PricingTestData.Rate(product, 180));
        return (product, list.Id);
    }

    /// <summary>An order on rent for one excavator, with its unit and booking saved.</summary>
    private async Task<(Order Order, Asset Asset, Booking Booking)> OnRentOrderAsync()
    {
        var world = await Api.CreateWorldAsync();
        var (product, priceList) = await ProductAndListAsync(world);
        var customer = await Api.CreateWalkInAsync("Ana Lee");
        var asset = await Api.CreateAssetAsync(product, world.Auckland, "EXC-0001");
        var booking = new Booking
        {
            GroupId = Guid.CreateVersion7(),
            AssetId = asset.Id,
            Kind = BookingKind.Order,
            StartAt = Pickup,
            EndAt = Pickup.AddDays(1),
            BlockedUntil = Pickup.AddDays(1).AddHours(1),
        };
        await Api.SaveAsync(booking);
        var order = OnRent(world.Auckland, customer.Id, priceList, product);
        order.Lines.Single().Assets.Single().AssetId = asset.Id;
        order.Lines.Single().Assets.Single().BookingId = booking.Id;
        await Api.SaveAsync(order);
        return (order, asset, booking);
    }

    private Order OnRent(Branch branch, int customerId, int priceListId, Product product) => new()
    {
        Number = OrderNumber.For(branch.Code, ++_numbers),
        BranchId = branch.Id,
        CustomerId = customerId,
        Status = OrderStatus.OnRent,
        PickupAt = Pickup,
        ReturnAt = Pickup.AddDays(1),
        PickupDate = new DateOnly(2027, 3, 2),
        ReturnDate = new DateOnly(2027, 3, 3),
        ActualPickupAt = Pickup,
        QuoteValidUntil = new DateOnly(2027, 3, 15),
        PriceListId = priceListId,
        Currency = Currency.NZD,
        DiscountPercent = 0,
        TaxRate = 0.15m,
        Gross = 180,
        Discount = 0,
        Subtotal = 180,
        Tax = 27,
        Total = 207,
        Lines = [Line(product, priceListId)],
    };

    private static OrderLine Line(Product product, int priceListId) => new()
    {
        ProductId = product.Id,
        Quantity = 1,
        PriceListId = priceListId,
        RatesSnapshot = Rates,
        IsHalfDay = false,
        ChargeableDays = 1,
        Breakdown = Breakdown,
        Gross = 180,
        Discount = 0,
        Net = 180,
        Assets = [new OrderLineAsset { PickedUpAt = Pickup }],
    };
}

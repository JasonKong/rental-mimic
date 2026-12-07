using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>
/// Orders for a customer with its own price list (M9): each line keeps the list it was priced
/// from, and a line from the customer's list never gets the discount, at the quote, at check-in
/// and after an edit.
/// </summary>
public sealed class CustomerListOrderTests(ApiFactory api) : OrderTestBase(api)
{
    /// <summary>From the test clock's start, Monday 22:00 in Auckland, to Tuesday 08:00, the default pickup.</summary>
    private static readonly TimeSpan ToPickup = TimeSpan.FromHours(10);

    /// <summary>From Tuesday 08:00 to Thursday 17:00, the default return.</summary>
    private static readonly TimeSpan ToReturn = TimeSpan.FromHours(57);

    private static readonly DateOnly January = new(2027, 1, 1);

    /// <summary>Harbour Builders' own list: the mini excavator at 160 a day, against North's 180.</summary>
    private PriceList OwnList { get; set; } = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        OwnList = await Api.CreateCustomerPriceListAsync("Harbour 2027", Account, January, rates: [PricingTestData.Rate(Mini, 160)]);
    }

    private OrderPriceList North => new(NorthList.Id, "North 2027", January, null);

    private OrderPriceList Own => new(OwnList.Id, "Harbour 2027", January, Account.Id);

    private object HarboursOrder() => NewOrder(customerId: Account.Id, lines: [(Mini.Id, 1), (Loader.Id, 1)]);

    [Fact]
    public async Task An_order_keeps_each_lines_list_and_a_line_from_the_customers_list_has_no_discount()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var order = await CreateOrderAsync(staff, HarboursOrder());

        // Three chargeable days: the mini at 160 without the discount, the loader at 150 with 12.5 % off.
        Assert.Equal(North, order.PriceList);
        var mini = order.Lines.Single(l => l.ProductId == Mini.Id);
        var loader = order.Lines.Single(l => l.ProductId == Loader.Id);
        Assert.Equal((Own, Nzd("160.00")), (mini.PriceList, mini.Rates.DayRate));
        Assert.Equal((Nzd("480.00"), Nzd("0.00"), Nzd("480.00")), (mini.Gross, mini.Discount, mini.Net));
        Assert.Equal((North, Nzd("450.00"), Nzd("56.25"), Nzd("393.75")), (loader.PriceList, loader.Gross, loader.Discount, loader.Net));
        Assert.Equal((Nzd("56.25"), Nzd("873.75")), (order.Discount, order.Subtotal));
        var stored = await Api.QueryAsync(db => db.Set<OrderLine>()
            .Where(l => l.OrderId == order.Id)
            .OrderBy(l => l.ProductId == Mini.Id ? 0 : 1)
            .Select(l => l.PriceListId)
            .ToListAsync(Ct));
        Assert.Equal([OwnList.Id, NorthList.Id], stored);
    }

    [Fact]
    public async Task Check_in_prices_a_line_from_the_customers_list_without_the_discount()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, HarboursOrder()));
        using var tuesday = await LaterAsync(ToPickup);
        var onRent = await CheckedOutAsync(tuesday, reserved);
        using var thursday = await LaterAsync(ToReturn);

        var returned = await CheckedInAsync(thursday, onRent);

        var mini = returned.Lines.Single(l => l.ProductId == Mini.Id);
        Assert.Equal((Own, Nzd("0.00"), Nzd("480.00")), (mini.PriceList, mini.Discount, mini.Net));
        Assert.Equal((Nzd("56.25"), Nzd("873.75")), (returned.Discount, returned.Subtotal));
    }

    [Fact]
    public async Task Editing_an_order_chooses_each_lines_list_again()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder());

        var harbour = await (await SendAsync(staff, HttpMethod.Put, $"/api/orders/{quote.Id}", EditMini(1, customerId: Account.Id), IfMatch(quote)))
            .ReadOkJsonAsync<OrderResponse>();
        var walkIn = await (await SendAsync(staff, HttpMethod.Put, $"/api/orders/{quote.Id}", EditMini(1), IfMatch(harbour)))
            .ReadOkJsonAsync<OrderResponse>();

        Assert.Equal((North, Nzd("540.00")), (quote.Lines.Single().PriceList, quote.Subtotal));
        Assert.Equal((Own, Nzd("0.00"), Nzd("480.00")), (harbour.Lines.Single().PriceList, harbour.Discount, harbour.Subtotal));
        Assert.Equal((North, Nzd("540.00")), (walkIn.Lines.Single().PriceList, walkIn.Subtotal));
    }
}

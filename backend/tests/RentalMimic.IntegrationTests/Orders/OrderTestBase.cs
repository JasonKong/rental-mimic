using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>
/// Three open branches with excavators and loaders, two customers and a price list per region.
/// The test clock starts on Monday 1 March 2027 at 22:00 in Auckland (20:00 in Sydney), so
/// "tomorrow" is Tuesday 2 March. North's mini excavator costs 180 a day, its loader 150 a day,
/// 90 a half day and at least 100; Australia's are 170 and 140, in AUD.
/// </summary>
public abstract class OrderTestBase(ApiFactory api) : ApiTest(api)
{
    public const string Tomorrow8 = "2027-03-02T08:00";
    public const string Thursday17 = "2027-03-04T17:00";

    protected World World { get; private set; } = null!;

    protected Product Mini { get; private set; } = null!;

    protected Product Loader { get; private set; } = null!;

    /// <summary>Auckland's two mini excavators, EXC-0001 and EXC-0002.</summary>
    protected IReadOnlyList<Asset> AucklandMinis { get; private set; } = [];

    protected Asset AucklandLoader { get; private set; } = null!;

    protected Customer WalkIn { get; private set; } = null!;

    /// <summary>An account customer with 12.5 % off.</summary>
    protected Customer Account { get; private set; } = null!;

    protected PriceList NorthList { get; private set; } = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        World = await Api.CreateWorldAsync();
        await Api.OpenAsync(World.Auckland);
        await Api.OpenAsync(World.Hamilton);
        await Api.OpenAsync(World.Sydney);
        var excavators = await Api.CreateCategoryAsync("Excavators");
        Mini = await Api.CreateProductAsync(excavators, "EXC-17", "1.7 t mini excavator");
        Loader = await Api.CreateProductAsync(excavators, "LDR-10", "Skid steer loader", turnaroundMinutes: 30);
        AucklandMinis =
        [
            await Api.CreateAssetAsync(Mini, World.Auckland, "EXC-0001"),
            await Api.CreateAssetAsync(Mini, World.Auckland, "EXC-0002"),
        ];
        AucklandLoader = await Api.CreateAssetAsync(Loader, World.Auckland, "LDR-0001");
        await Api.CreateAssetAsync(Mini, World.Hamilton, "EXC-0101");
        await Api.CreateAssetAsync(Mini, World.Sydney, "EXC-0201");
        WalkIn = await Api.CreateWalkInAsync("Ana Lee");
        Account = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 12.5m);
        NorthList = await Api.CreatePriceListAsync(
            "North 2027",
            World.North,
            new DateOnly(2027, 1, 1),
            rates: [PricingTestData.Rate(Mini, 180), PricingTestData.Rate(Loader, 150, halfDay: 90, minimum: 100)]);
        await Api.CreatePriceListAsync(
            "Australia 2027",
            World.Australia,
            new DateOnly(2027, 1, 1),
            rates: [PricingTestData.Rate(Mini, 170), PricingTestData.Rate(Loader, 140, halfDay: 80)]);
    }

    /// <summary>A create request; by default one mini excavator at Auckland for the walk-in customer, Tuesday 08:00 to Thursday 17:00.</summary>
    protected object NewOrder(
        int? branchId = null,
        int? customerId = null,
        string pickupAt = Tomorrow8,
        string returnAt = Thursday17,
        string? notes = null,
        params (int ProductId, int Quantity)[] lines) => new
    {
        branchId = branchId ?? World.Auckland.Id,
        customerId = customerId ?? WalkIn.Id,
        pickupAt,
        returnAt,
        lines = (lines.Length == 0 ? [(Mini.Id, 1)] : lines).Select(l => new { productId = l.ProductId, quantity = l.Quantity }).ToArray(),
        notes,
    };

    /// <summary>An update request with one line.</summary>
    protected static object Edit(int customerId, int quantity, string pickupAt = Tomorrow8, string returnAt = Thursday17, int productId = 0) => new
    {
        customerId,
        pickupAt,
        returnAt,
        lines = new[] { new { productId, quantity } },
    };

    /// <summary>An update request for <paramref name="quantity"/> mini excavators; by default for the walk-in customer, Tuesday 08:00 to Thursday 17:00.</summary>
    protected object EditMini(int quantity, string pickupAt = Tomorrow8, string returnAt = Thursday17, int? customerId = null) =>
        Edit(customerId ?? WalkIn.Id, quantity, pickupAt, returnAt, Mini.Id);

    /// <summary>Sends a request with optional <c>If-Match</c> and <c>Idempotency-Key</c> headers.</summary>
    protected static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, object? body = null, string? ifMatch = null, string? key = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: TestJson.Options);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (key is not null)
        {
            request.Headers.Add(IdempotencyKeys.HeaderName, key);
        }

        return await client.SendAsync(request, Ct);
    }

    protected static async Task<OrderResponse> CreateOrderAsync(HttpClient client, object body) =>
        await (await SendAsync(client, HttpMethod.Post, "/api/orders", body)).ReadOkJsonAsync<OrderResponse>(HttpStatusCode.Created);

    protected static async Task<OrderResponse> GetOrderAsync(HttpClient client, int id) =>
        await (await client.GetAsync(new Uri($"/api/orders/{id}", UriKind.Relative), Ct)).ReadOkJsonAsync<OrderResponse>();

    protected static async Task<T> GetAsync<T>(HttpClient client, string url) =>
        await (await client.GetAsync(new Uri(url, UriKind.Relative), Ct)).ReadOkJsonAsync<T>();

    protected static string IfMatch(OrderResponse order) => $"\"{order.Version}\"";

    protected static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, OrderResponse order, Guid[]? holds = null, string? key = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{order.Id}/confirm", new { holdGroupIds = holds }, IfMatch(order), key);

    protected static async Task<OrderResponse> ConfirmedAsync(HttpClient client, OrderResponse order, Guid[]? holds = null) =>
        await (await ConfirmAsync(client, order, holds)).ReadOkJsonAsync<OrderResponse>();

    /// <summary>A check-out request that confirms every allocated unit.</summary>
    protected static object AsAllocated(OrderResponse order) =>
        new { units = order.Lines.SelectMany(l => l.Assets).Select(a => new { assetId = a.AssetId, assetTag = a.AssetTag }).ToArray() };

    /// <summary>A check-in request with every unit back in good condition.</summary>
    protected static object AllGood(OrderResponse order) =>
        new { units = order.Lines.SelectMany(l => l.Assets).Select(a => new { assetId = a.AssetId, condition = ReturnCondition.Good }).ToArray() };

    protected static async Task<OrderResponse> CheckedOutAsync(HttpClient client, OrderResponse order) =>
        await (await SendAsync(client, HttpMethod.Post, $"/api/orders/{order.Id}/check-out", AsAllocated(order), IfMatch(order)))
            .ReadOkJsonAsync<OrderResponse>();

    /// <summary>The customer pays what the order still owes at the branch, which an order needs to close (M16). Answers the order again, at its new version.</summary>
    protected static async Task<OrderResponse> PaidInFullAsync(HttpClient client, OrderResponse order)
    {
        var settlement = await GetAsync<RentalMimic.Api.Modules.Billing.SettlementResponse>(client, $"/api/orders/{order.Id}/settlement");
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/orders/{order.Id}/payments",
            new { kind = "Payment", method = "Cash", amount = decimal.Parse(settlement.Balance.Amount, System.Globalization.CultureInfo.InvariantCulture) },
            IfMatch(order));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await GetOrderAsync(client, order.Id);
    }

    protected static async Task<OrderResponse> CheckedInAsync(HttpClient client, OrderResponse order) =>
        await (await SendAsync(client, HttpMethod.Post, $"/api/orders/{order.Id}/check-in", AllGood(order), IfMatch(order)))
            .ReadOkJsonAsync<OrderResponse>();

    /// <summary>Moves the clock on and signs in again, since a session lasts 10 hours.</summary>
    protected async Task<HttpClient> LaterAsync(TimeSpan by, string email = TestData.AucklandStaffEmail)
    {
        Api.Time.Advance(by);
        return await SignedInClientAsync(email);
    }

    protected Task<List<OrderEvent>> EventsAsync(int orderId) =>
        Api.QueryAsync(db => db.Set<OrderEvent>().Where(e => e.OrderId == orderId).OrderBy(e => e.Id).ToListAsync(Ct));

    /// <summary>The order's unit tags, line by line.</summary>
    protected static string[] Tags(OrderResponse order) => [.. order.Lines.SelectMany(l => l.Assets).Select(a => a.AssetTag)];

    /// <summary>Changes an asset's status directly, as a manager could have done meanwhile.</summary>
    protected Task<int> SetStatusAsync(Asset asset, AssetStatus status) =>
        Api.QueryAsync(db => db.Set<Asset>().Where(a => a.Id == asset.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, status), Ct));

    protected Task<int> OrderCountAsync() => Api.QueryAsync(db => db.Set<Order>().CountAsync(Ct));

    protected Task<List<Booking>> BookingsAsync() =>
        Api.QueryAsync(db => db.Set<Booking>().AsNoTracking().OrderBy(b => b.Id).ToListAsync(Ct));

    protected static Money Nzd(string amount) => new(amount, Currency.NZD);
}

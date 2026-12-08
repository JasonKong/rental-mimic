using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;

namespace RentalMimic.IntegrationTests.Payments;

/// <summary>What the M14 payment tests share: a signed-in buyer, an online order placed from the cart, and the fake provider.</summary>
public abstract class PaymentTestBase(ApiFactory api) : OrderTestBase(api)
{
    protected const string Buyer = "buyer@harbour.example";
    protected const string Thursday8 = "2027-03-04T08:00";
    protected const string Friday17 = "2027-03-05T17:00";
    protected static readonly TimeSpan Auckland = TimeSpan.FromHours(13);

    protected FakeGateway Fake => Api.Services.GetRequiredService<FakeGateway>();

    protected async Task<HttpClient> BuyerAsync(string email = Buyer, int? customerId = null)
    {
        await Api.CreateCustomerLoginAsync(email, customerId ?? Account.Id);
        return await Api.SignedInShopClientAsync(email);
    }

    protected Task<int?> LoginIdAsync() =>
        Api.QueryAsync(db => db.Users.Where(u => u.Email == Buyer).Select(u => (int?)u.Id).SingleAsync(Ct));

    /// <summary>Adds a mini to an empty cart and places it.</summary>
    protected async Task<ShopOrderResponse> PlaceAsync(HttpClient client)
    {
        var cart = await (await SendAsync(
                client,
                HttpMethod.Post,
                "/api/shop/cart/lines",
                new { product = Mini.Slug, quantity = 1, branch = "auckland", pickupAt = Thursday8, returnAt = Friday17 }))
            .ReadOkJsonAsync<CartResponse>();
        return await (await SendAsync(
                client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = cart.Price!.Total.Amount }, $"\"{cart.Version}\""))
            .ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);
    }

    protected Task<Payment> PaymentAsync() => Api.QueryAsync(db => db.Payments().AsNoTracking().SingleAsync(Ct));

    protected static decimal Amount(RentalMimic.Api.Modules.Pricing.Money money) => decimal.Parse(money.Amount, CultureInfo.InvariantCulture);
}

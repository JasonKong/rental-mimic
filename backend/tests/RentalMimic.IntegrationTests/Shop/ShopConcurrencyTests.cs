using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M13 concurrency: customers and staff racing for the last unit never sell it twice,
/// and one login's cart changes sent at once leave a cart that matches what it holds. CI's
/// concurrency job runs this class with the hold tests, many times in a row.
/// </summary>
public sealed class ShopConcurrencyTests(ApiFactory api) : OrderTestBase(api)
{
    [Fact]
    public async Task Of_five_customers_and_a_staff_member_ordering_the_last_unit_at_once_exactly_one_gets_it()
    {
        // Each customer holds Auckland's one loader in turn; each hold runs out before the next.
        var buyers = new List<(HttpClient Client, CartResponse Cart)>();
        for (var i = 1; i <= 5; i++)
        {
            var email = $"builder{i}@example.test";
            var customer = await Api.CreateAccountAsync($"Builder {i} Ltd", email);
            await Api.CreateCustomerLoginAsync(email, customer.Id);
            var client = await Api.SignedInShopClientAsync(email);
            buyers.Add((client, await AddAsync(client, Loader.Slug, 1)));
            Api.Time.Advance(HoldRules.Lifetime + TimeSpan.FromMinutes(1));
        }

        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(lines: (Loader.Id, 1)));

        var responses = await Task.WhenAll([
            ConfirmAsync(staff, quote),
            .. buyers.Select(b => SendAsync(
                b.Client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = b.Cart.Price!.Total.Amount }, $"\"{b.Cart.Version}\"")),
        ]);

        Assert.Single(responses, r => r.IsSuccessStatusCode);
        foreach (var refused in responses.Where(r => !r.IsSuccessStatusCode))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
            Assert.Equal("NOT_AVAILABLE", problem.RootElement.GetProperty("code").GetString());
        }

        var orderBookings = (await BookingsAsync()).Where(b => b.Kind == BookingKind.Order && b.Status == BookingStatus.Active).ToList();
        Assert.Equal(AucklandLoader.Id, Assert.Single(orderBookings).AssetId);
        Assert.Equal(1, await Api.QueryAsync(db => db.Set<Order>().CountAsync(o => o.Status == OrderStatus.Reserved, Ct)));
        // A customer's order deletes their cart; the others keep theirs.
        var customerWon = responses.Skip(1).Any(r => r.IsSuccessStatusCode);
        Assert.Equal(customerWon ? 4 : 5, await Api.QueryAsync(db => db.Set<Cart>().CountAsync(Ct)));
    }

    [Fact]
    public async Task One_logins_adds_sent_at_once_leave_a_cart_that_holds_exactly_what_it_says()
    {
        await Api.CreateCustomerLoginAsync("buyer@harbour.example", Account.Id);
        using var client = await Api.SignedInShopClientAsync("buyer@harbour.example");

        // Auckland has two minis: two adds of one fit, the rest find none free.
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SendAsync(
            client,
            HttpMethod.Post,
            "/api/shop/cart/lines",
            new { product = Mini.Slug, quantity = 1, branch = "auckland", pickupAt = Tomorrow8, returnAt = Thursday17 })));

        Assert.Equal(
            new Dictionary<HttpStatusCode, int> { [HttpStatusCode.OK] = 2, [HttpStatusCode.Conflict] = 4 },
            responses.GroupBy(r => r.StatusCode).ToDictionary(g => g.Key, g => g.Count()));
        var cart = await (await client.GetAsync(new Uri("/api/shop/cart", UriKind.Relative), Ct)).ReadOkJsonAsync<CartResponse>();
        var line = Assert.Single(cart.Lines);
        Assert.Equal((2, true), (line.Quantity, line.Held));
        var held = (await BookingsAsync()).Where(b => b.Kind == BookingKind.Hold && b.Status == BookingStatus.Active).ToList();
        Assert.Equal(2, held.Count);
        Assert.Equal(2, held.Select(b => b.AssetId).Distinct().Count());
    }

    [Fact]
    public async Task One_logins_different_products_added_at_once_all_land_in_one_cart()
    {
        await Api.CreateCustomerLoginAsync("buyer@harbour.example", Account.Id);
        using var client = await Api.SignedInShopClientAsync("buyer@harbour.example");

        var responses = await Task.WhenAll(new[] { Mini.Slug, Loader.Slug }.Select(product => SendAsync(
            client,
            HttpMethod.Post,
            "/api/shop/cart/lines",
            new { product, quantity = 1, branch = "auckland", pickupAt = Tomorrow8, returnAt = Thursday17 })));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var cart = await (await client.GetAsync(new Uri("/api/shop/cart", UriKind.Relative), Ct)).ReadOkJsonAsync<CartResponse>();
        Assert.Equal(
            new[] { Loader.Slug, Mini.Slug }.Order(StringComparer.Ordinal),
            cart.Lines.Select(l => l.Product).Order(StringComparer.Ordinal));
        Assert.Equal(1, await Api.QueryAsync(db => db.Set<Cart>().CountAsync(Ct)));
    }

    private static async Task<CartResponse> AddAsync(HttpClient client, string product, int quantity) =>
        await (await SendAsync(
                client,
                HttpMethod.Post,
                "/api/shop/cart/lines",
                new { product, quantity, branch = "auckland", pickupAt = Tomorrow8, returnAt = Thursday17 }))
            .ReadOkJsonAsync<CartResponse>();
}

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M13 cart: a set of holds placed by the customer's login, at one branch for one
/// period, priced for the customer, at most 20 units, and changes that cannot be held changing nothing.
/// </summary>
public sealed class ShopCartTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Buyer = "buyer@harbour.example";
    private const string Friday8 = "2027-03-05T08:00";
    private const string Friday17 = "2027-03-05T17:00";

    [Fact]
    public async Task A_login_without_a_cart_gets_an_empty_one_never_cached()
    {
        using var client = await BuyerAsync();

        var response = await client.GetAsync(new Uri("/api/shop/cart", UriKind.Relative), Ct);
        var cart = await response.ReadOkJsonAsync<CartResponse>();

        Assert.Equal((null, null, null, 0, null, null), (cart.Branch, cart.PickupAt, cart.ReturnAt, cart.Units, cart.Price, cart.Version));
        Assert.Empty(cart.Lines);
        Assert.Null(response.Headers.ETag);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Adding_a_line_holds_its_units_by_the_login_and_prices_them_for_the_customer()
    {
        using var client = await BuyerAsync();
        var login = await LoginIdAsync(Buyer);

        var response = await AddAsync(client, Mini.Slug, 1);
        var cart = await response.ReadOkJsonAsync<CartResponse>();

        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal($"\"{cart.Version}\"", response.Headers.ETag?.Tag);
        Assert.Equal(new ShopBranchRef("auckland", "Auckland"), cart.Branch);
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 8, 0, 0, TimeSpan.FromHours(13)), cart.PickupAt);
        var line = Assert.Single(cart.Lines);
        Assert.Equal((Mini.Slug, Mini.Name, 1, true), (line.Product, line.Name, line.Quantity, line.Held));
        Assert.Equal(Api.Time.GetUtcNow() + HoldRules.Lifetime, line.HeldUntil);
        Assert.Equal(new CartLinePrice(false, 3, Nzd("540.00"), Nzd("67.50"), Nzd("472.50")), line.Price);
        var quote = await StaffQuoteAsync((Mini.Id, 1));
        Assert.Equal(
            new CartPrice(Currency.NZD, 12.5m, quote.Gross, quote.Discount, quote.Subtotal, 0.15m, quote.Tax, quote.Total),
            cart.Price);
        var hold = Assert.Single(await BookingsAsync());
        Assert.Equal((BookingKind.Hold, BookingStatus.Active, login), (hold.Kind, hold.Status, hold.CreatedBy));
    }

    [Fact]
    public async Task Adding_to_a_line_holds_the_new_quantity_in_a_group_of_its_own()
    {
        using var client = await BuyerAsync();

        await AddAsync(client, Mini.Slug, 1);
        var cart = await (await AddAsync(client, Mini.Slug, 1, branch: null, pickupAt: null, returnAt: null)).ReadOkJsonAsync<CartResponse>();

        Assert.Equal((2, 2, true), (Assert.Single(cart.Lines).Quantity, cart.Units, cart.Lines[0].Held));
        var bookings = await BookingsAsync();
        Assert.Equal([BookingStatus.Released, BookingStatus.Active, BookingStatus.Active], bookings.Select(b => b.Status));
        Assert.Single(bookings.Where(b => b.Status == BookingStatus.Active).Select(b => b.GroupId).Distinct());
    }

    [Fact]
    public async Task Too_few_units_free_is_not_available_naming_the_product_without_a_count_and_changes_nothing()
    {
        using var client = await BuyerAsync();
        var before = await (await AddAsync(client, Mini.Slug, 2)).ReadOkJsonAsync<CartResponse>();

        var refused = await AddAsync(client, Loader.Slug, 2);

        await AssertProblem(refused, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(Loader.Slug, problem.RootElement.GetProperty("product").GetString());
        Assert.False(problem.RootElement.TryGetProperty("free", out _));
        var after = await GetCartAsync(client);
        Assert.Equal((before.Version, 1), (after.Version, after.Lines.Count));
        Assert.Equal(2, (await BookingsAsync()).Count);
    }

    [Fact]
    public async Task Another_customers_holds_are_untouched()
    {
        using var other = await BuyerAsync("other@harbour.example");
        await AddAsync(other, Mini.Slug, 1);
        using var client = await BuyerAsync();

        var refused = await AddAsync(client, Mini.Slug, 2);
        var added = await (await AddAsync(client, Mini.Slug, 1)).ReadOkJsonAsync<CartResponse>();

        await AssertProblem(refused, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        Assert.True(Assert.Single(added.Lines).Held);
        Assert.True(Assert.Single((await GetCartAsync(other)).Lines).Held);
        Assert.Equal(2, (await BookingsAsync()).Count(b => b.Status == BookingStatus.Active));
    }

    [Fact]
    public async Task Changing_the_branch_or_period_holds_every_line_again()
    {
        using var client = await BuyerAsync();
        await AddAsync(client, Mini.Slug, 1);
        var cart = await (await AddAsync(client, Loader.Slug, 1, branch: null, pickupAt: null, returnAt: null)).ReadOkJsonAsync<CartResponse>();

        var moved = await (await SetAsync(client, cart, "auckland", Friday8, Friday17)).ReadOkJsonAsync<CartResponse>();

        Assert.Equal(new DateTimeOffset(2027, 3, 5, 8, 0, 0, TimeSpan.FromHours(13)), moved.PickupAt);
        Assert.All(moved.Lines, line => Assert.True(line.Held));
        Assert.Equal(1, moved.Lines[0].Price!.ChargeableDays);
        var live = (await BookingsAsync()).Where(b => b.Status == BookingStatus.Active).ToList();
        Assert.Equal(2, live.Count);
        Assert.All(live, b => Assert.Equal(moved.PickupAt, b.StartAt));
    }

    [Fact]
    public async Task A_change_of_period_that_cannot_be_held_changes_nothing()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await (await staff.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Loader.Id, quantity = 1, startAt = Friday8, endAt = Friday17 }))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);
        using var client = await BuyerAsync();
        await AddAsync(client, Mini.Slug, 1);
        var cart = await (await AddAsync(client, Loader.Slug, 1, branch: null, pickupAt: null, returnAt: null)).ReadOkJsonAsync<CartResponse>();

        var refused = await SetAsync(client, cart, "auckland", Friday8, Friday17);

        await AssertProblem(refused, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(Loader.Slug, problem.RootElement.GetProperty("product").GetString());
        var after = await GetCartAsync(client);
        Assert.Equal((cart.Version, cart.PickupAt), (after.Version, after.PickupAt));
        Assert.All(after.Lines, line => Assert.True(line.Held));
        Assert.Equal(3, (await BookingsAsync()).Count(b => b.Status == BookingStatus.Active));
    }

    [Fact]
    public async Task Setting_the_branch_and_period_needs_the_carts_version()
    {
        using var client = await BuyerAsync();
        var cart = await (await AddAsync(client, Mini.Slug, 1)).ReadOkJsonAsync<CartResponse>();
        var body = new { branch = "auckland", pickupAt = Friday8, returnAt = Friday17 };

        var missing = await SendAsync(client, HttpMethod.Put, "/api/shop/cart", body);
        await AddAsync(client, Mini.Slug, 1, branch: null, pickupAt: null, returnAt: null);
        var stale = await SendAsync(client, HttpMethod.Put, "/api/shop/cart", body, $"\"{cart.Version}\"");

        await AssertProblem(missing, HttpStatusCode.PreconditionRequired, "VERSION_REQUIRED");
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
    }

    [Fact]
    public async Task A_cart_holds_at_most_20_units()
    {
        using var client = await BuyerAsync();
        await AddAsync(client, Mini.Slug, 1);
        await AddAsync(client, Loader.Slug, 1, branch: null, pickupAt: null, returnAt: null);

        var tooMany = await SendAsync(client, HttpMethod.Put, $"/api/shop/cart/lines/{Mini.Slug}", new { quantity = 20 });
        var outOfRange = await SendAsync(client, HttpMethod.Put, $"/api/shop/cart/lines/{Mini.Slug}", new { quantity = 21 });

        await AssertFieldError(tooMany, "quantity");
        await AssertFieldError(outOfRange, "quantity");
        Assert.Equal(2, (await GetCartAsync(client)).Units);
    }

    [Fact]
    public async Task Changing_a_quantity_holds_the_line_again_and_removing_it_releases_its_hold()
    {
        using var client = await BuyerAsync();
        await AddAsync(client, Mini.Slug, 1);

        var two = await (await SendAsync(client, HttpMethod.Put, $"/api/shop/cart/lines/{Mini.Slug}", new { quantity = 2 }))
            .ReadOkJsonAsync<CartResponse>();
        var removed = await (await SendAsync(client, HttpMethod.Delete, $"/api/shop/cart/lines/{Mini.Slug}"))
            .ReadOkJsonAsync<CartResponse>();
        var missing = await SendAsync(client, HttpMethod.Delete, $"/api/shop/cart/lines/{Mini.Slug}");

        Assert.Equal(2, Assert.Single(two.Lines).Quantity);
        Assert.Empty(removed.Lines);
        Assert.NotNull(removed.Version);
        Assert.All(await BookingsAsync(), b => Assert.Equal(BookingStatus.Released, b.Status));
        await AssertProblem(missing, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Lines_whose_holds_ran_out_are_held_again_when_their_units_are_still_free()
    {
        using var client = await BuyerAsync();
        await AddAsync(client, Mini.Slug, 1);
        await AddAsync(client, Loader.Slug, 1, branch: null, pickupAt: null, returnAt: null);
        Api.Time.Advance(HoldRules.Lifetime + TimeSpan.FromMinutes(1));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await (await staff.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Loader.Id, quantity = 1, startAt = Tomorrow8, endAt = Thursday17 }))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);

        var expired = await GetCartAsync(client);
        var again = await (await SendAsync(client, HttpMethod.Post, "/api/shop/cart/hold")).ReadOkJsonAsync<CartResponse>();

        Assert.Equal([false, false], expired.Lines.Select(l => l.Held));
        Assert.Equal([(Mini.Slug, true, 1), (Loader.Slug, false, 1)], again.Lines.Select(l => (l.Product, l.Held, l.Quantity)));
        Assert.Equal(Api.Time.GetUtcNow() + HoldRules.Lifetime, again.Lines[0].HeldUntil);
    }

    [Fact]
    public async Task The_first_line_brings_the_branch_and_period_and_a_later_one_must_keep_them()
    {
        using var client = await BuyerAsync();

        var nothing = await AddAsync(client, Mini.Slug, 1, branch: null, pickupAt: null, returnAt: null);
        await AddAsync(client, Mini.Slug, 1);
        var other = await AddAsync(client, Loader.Slug, 1, pickupAt: Friday8, returnAt: Friday17);
        var same = await AddAsync(client, Loader.Slug, 1);

        await AssertFieldError(nothing, "branch");
        await AssertFieldError(nothing, "pickupAt");
        await AssertFieldError(nothing, "returnAt");
        await AssertFieldError(other, "branch");
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
    }

    public static TheoryData<string, string, string> BadPeriods => new()
    {
        { "2027-03-01T08:00", Thursday17, "pickupAt" },
        { "2027-03-07T08:00", "2027-03-08T17:00", "pickupAt" },
        { Tomorrow8, "2027-03-02T18:00", "returnAt" },
        { Tomorrow8, "2027-03-02T07:00", "returnAt" },
    };

    [Theory]
    [MemberData(nameof(BadPeriods))]
    public async Task The_period_follows_an_orders_rules(string pickupAt, string returnAt, string field)
    {
        using var client = await BuyerAsync();

        await AssertFieldError(await AddAsync(client, Mini.Slug, 1, pickupAt: pickupAt, returnAt: returnAt), field);
        Assert.Empty(await BookingsAsync());
    }

    [Fact]
    public async Task Only_a_login_with_a_confirmed_email_and_an_active_customer_books()
    {
        await Api.CreateCustomerLoginAsync("new@harbour.example");
        using var unconfirmed = await Api.SignedInShopClientAsync("new@harbour.example");
        var closed = await Api.CreateAccountAsync("Closed Builders", "closed@builders.example", 0m);
        await Api.QueryAsync(db => db.Set<Customer>().Where(c => c.Id == closed.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, false), Ct));
        using var inactive = await BuyerAsync("closed@builders.example", closed.Id);
        using var signedOut = Api.CreateShopClient();

        foreach (var client in new[] { unconfirmed, inactive })
        {
            await AssertProblem(await client.GetAsync(new Uri("/api/shop/cart", UriKind.Relative), Ct), HttpStatusCode.Forbidden, "FORBIDDEN");
            await AssertProblem(await AddAsync(client, Mini.Slug, 1), HttpStatusCode.Forbidden, "FORBIDDEN");
        }

        await AssertProblem(await AddAsync(signedOut, Mini.Slug, 1), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        Assert.Empty(await BookingsAsync());
    }

    [Fact]
    public async Task Cart_changes_count_towards_a_limit_per_login()
    {
        await LoginAsync(Buyer);
        await LoginAsync("other@harbour.example");
        await using var host = Api.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:Cart:PermitLimit", "2"));
        using var client = await host.SignedInShopClientAsync(Buyer);
        using var other = await host.SignedInShopClientAsync("other@harbour.example");

        var statuses = new List<HttpStatusCode>();
        for (var change = 0; change < 3; change++)
        {
            statuses.Add((await AddAsync(client, Mini.Slug, 1, branch: change == 0 ? "auckland" : null)).StatusCode);
        }

        var reads = await client.GetAsync(new Uri("/api/shop/cart", UriKind.Relative), Ct);
        var refused = await AddAsync(client, Mini.Slug, 1, branch: null);
        var otherLogin = await AddAsync(other, Loader.Slug, 1);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
        Assert.Equal(HttpStatusCode.OK, reads.StatusCode);
        await AssertProblem(refused, HttpStatusCode.TooManyRequests, "TOO_MANY_REQUESTS");
        Assert.NotNull(refused.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, otherLogin.StatusCode);
    }

    [Fact]
    public async Task A_cart_without_a_line_for_a_day_is_deleted()
    {
        using var client = await BuyerAsync();
        using var other = await BuyerAsync("other@harbour.example");
        await AddAsync(client, Mini.Slug, 1);
        await SendAsync(client, HttpMethod.Delete, $"/api/shop/cart/lines/{Mini.Slug}");
        await AddAsync(other, Mini.Slug, 1);
        var now = Api.Time.GetUtcNow();

        var early = await CleanUpAsync(now + ShopCartRules.EmptyLifetime - TimeSpan.FromMinutes(1));
        var late = await CleanUpAsync(now + ShopCartRules.EmptyLifetime + TimeSpan.FromMinutes(1));

        Assert.Equal((0, 1), (early, late));
        Assert.Empty((await GetCartAsync(client)).Lines);
        Assert.Null((await GetCartAsync(client)).Version);
        Assert.Single((await GetCartAsync(other)).Lines);
    }

    /// <summary>A signed-in login; the buyer's is Harbour Builders', and any other has an account customer of its own.</summary>
    private async Task<HttpClient> BuyerAsync(string email = Buyer, int? customerId = null)
    {
        await LoginAsync(email, customerId);
        return await Api.SignedInShopClientAsync(email);
    }

    private async Task LoginAsync(string email, int? customerId = null) =>
        await Api.CreateCustomerLoginAsync(
            email, customerId ?? (email == Buyer ? Account.Id : (await Api.CreateAccountAsync($"Customer of {email}", email)).Id));

    private static Task<HttpResponseMessage> AddAsync(
        HttpClient client, string product, int quantity, string? branch = "auckland", string? pickupAt = Tomorrow8, string? returnAt = Thursday17) =>
        SendAsync(client, HttpMethod.Post, "/api/shop/cart/lines", new { product, quantity, branch, pickupAt, returnAt });

    private static Task<HttpResponseMessage> SetAsync(HttpClient client, CartResponse cart, string branch, string pickupAt, string returnAt) =>
        SendAsync(client, HttpMethod.Put, "/api/shop/cart", new { branch, pickupAt, returnAt }, $"\"{cart.Version}\"");

    private static async Task<CartResponse> GetCartAsync(HttpClient client) =>
        await (await client.GetAsync(new Uri("/api/shop/cart", UriKind.Relative), Ct)).ReadOkJsonAsync<CartResponse>();

    private Task<int> LoginIdAsync(string email) =>
        Api.QueryAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));

    private async Task<QuoteResponse> StaffQuoteAsync(params (int ProductId, int Quantity)[] lines)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        return await (await staff.SendJsonAsync(
                HttpMethod.Post,
                "/api/pricing/quote",
                new
                {
                    branchId = World.Auckland.Id,
                    pickupAt = Tomorrow8,
                    returnAt = Thursday17,
                    customerId = Account.Id,
                    lines = lines.Select(l => new { productId = l.ProductId, quantity = l.Quantity }).ToArray(),
                }))
            .ReadOkJsonAsync<QuoteResponse>();
    }

    private async Task<int> CleanUpAsync(DateTimeOffset now)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await CartCleanup.RemoveEmptyAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), now, Ct);
    }
}

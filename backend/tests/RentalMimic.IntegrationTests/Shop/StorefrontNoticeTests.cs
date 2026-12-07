using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M11 storefront notices: an outbox row for each cache tag a change drops, added in
/// the change's own transaction, and a sender that tells the storefront and tries again later.
/// </summary>
public sealed class StorefrontNoticeTests(ApiFactory api) : ApiTest(api)
{
    private const string HookUrl = "http://storefront.test/hooks/revalidate";
    private const string Secret = "a-made-up-revalidate-secret-of-40-chars!";

    private readonly FakeStorefront _storefront = new();

    [Fact]
    public async Task A_change_through_the_api_adds_a_notice_for_each_tag_it_drops()
    {
        var world = await Api.CreateWorldAsync();
        await using var host = StorefrontHost();
        using var admin = await SignedInAsync(host, TestData.AdminEmail);

        (await admin.PostAsJsonAsync("/api/categories", new { name = "Earthmoving" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["categories", "products"], await TagsAsync());

        await ClearAsync();
        (await admin.PostAsJsonAsync($"/api/branches/{world.Auckland.Id}/closures", new { date = "2027-04-02", reason = "Good Friday" }, Ct))
            .EnsureSuccessStatusCode();
        Assert.Equal(["branches"], await TagsAsync());
    }

    [Fact]
    public async Task A_save_records_each_tag_once_and_nothing_for_what_the_storefront_does_not_show()
    {
        var world = await Api.CreateWorldAsync();
        var product = await Api.CreateProductAsync(await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving")), "EXC-17", "Mini excavator");
        await using var host = StorefrontHost();
        await ClearAsync();

        await SaveInAsync(host, async db =>
        {
            var saved = await db.Set<Product>().SingleAsync(p => p.Id == product.Id, Ct);
            saved.Name = "Mini digger";
            db.Add(new Category { Name = "Lifting", Slug = "lifting" });
        });
        Assert.Equal(["categories", "products"], await TagsAsync());

        await ClearAsync();
        await Api.CreateAssetAsync(product, world.Auckland, "EXC-0001");
        Assert.Empty(await TagsAsync());
    }

    [Fact]
    public async Task A_change_that_fails_or_is_rolled_back_adds_no_notice()
    {
        var excavators = await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving"));
        await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator");
        await using var host = StorefrontHost();
        await ClearAsync();

        // The same SKU again breaks the unique index when the save reaches the database.
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveInAsync(host, db =>
        {
            db.Add(new Product { CategoryId = excavators.Id, Sku = "EXC-17", Name = "Copy", Slug = "copy" });
            return Task.CompletedTask;
        }));
        Assert.Empty(await TagsAsync());

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(Ct);
                db.Add(new Category { Name = "Lifting", Slug = "lifting" });
                await db.SaveChangesAsync(Ct);
                await transaction.RollbackAsync(Ct);
            });
        }

        Assert.Empty(await TagsAsync());
    }

    [Fact]
    public async Task Without_a_storefront_nothing_is_recorded()
    {
        await Api.CreateCategoryAsync("Earthmoving");

        Assert.Empty(await TagsAsync());
    }

    [Fact]
    public async Task The_sender_posts_the_due_tags_once_each_with_the_secret_and_deletes_them()
    {
        var now = Api.Time.GetUtcNow();
        await Api.SaveAsync(
            Notice("products", now), Notice("categories", now), Notice("products", now.AddSeconds(-1)), Notice("branches", now.AddSeconds(5)));
        await using var host = StorefrontHost();

        Assert.Equal(3, await SendDueAsync(host));

        var request = Assert.Single(_storefront.Requests);
        Assert.Equal(HookUrl, request.Url);
        Assert.Equal($"Bearer {Secret}", request.Authorization);
        Assert.Equal("""{"tags":["categories","products"]}""", request.Body);
        Assert.Equal(["branches"], await TagsAsync());
    }

    [Fact]
    public async Task A_refused_send_is_tried_again_after_5_seconds_doubling_to_5_minutes_and_given_up_after_20_tries()
    {
        await Api.SaveAsync(Notice("products", Api.Time.GetUtcNow()));
        await using var host = StorefrontHost();
        _storefront.Status = HttpStatusCode.ServiceUnavailable;
        var waits = new List<double>();

        for (var attempt = 1; attempt < StorefrontNoticeSender.MaxAttempts; attempt++)
        {
            var sentAt = Api.Time.GetUtcNow();
            Assert.Equal(0, await SendDueAsync(host));
            var notice = await Api.QueryAsync(db => db.Set<StorefrontNotice>().SingleAsync(Ct));
            Assert.Equal(attempt, notice.Attempts);
            waits.Add((notice.NextAttemptAt - sentAt).TotalSeconds);

            // Not due a moment early.
            Api.Time.SetUtcNow(notice.NextAttemptAt.AddSeconds(-1));
            await SendDueAsync(host);
            Assert.Equal(attempt, _storefront.Requests.Count);
            Api.Time.SetUtcNow(notice.NextAttemptAt);
        }

        Assert.Equal([5, 10, 20, 40, 80, 160, 300, 300], waits.Take(8));
        await SendDueAsync(host);
        Assert.Equal(StorefrontNoticeSender.MaxAttempts, _storefront.Requests.Count);
        Assert.Empty(await TagsAsync());
    }

    [Fact]
    public async Task A_storefront_that_cannot_be_reached_is_tried_again_too()
    {
        await Api.SaveAsync(Notice("branches", Api.Time.GetUtcNow()));
        await using var host = StorefrontHost();
        _storefront.Unreachable = true;

        Assert.Equal(0, await SendDueAsync(host));

        var notice = await Api.QueryAsync(db => db.Set<StorefrontNotice>().SingleAsync(Ct));
        Assert.Equal((1, Api.Time.GetUtcNow().AddSeconds(5)), (notice.Attempts, notice.NextAttemptAt));
    }

    [Theory]
    [InlineData(HookUrl, "too-short")]
    [InlineData("storefront.test/hooks/revalidate", Secret)]
    [InlineData("ftp://storefront.test/hooks/revalidate", Secret)]
    public void A_storefront_without_an_absolute_url_or_a_long_secret_stops_the_api_starting(string url, string secret)
    {
        using var host = Api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Storefront:RevalidateUrl", url);
            builder.UseSetting("Storefront:RevalidateSecret", secret);
        });

        Assert.Throws<OptionsValidationException>(() => host.Server);
    }

    private static StorefrontNotice Notice(string tag, DateTimeOffset due) =>
        new() { Tag = tag, CreatedAt = due, NextAttemptAt = due };

    /// <summary>
    /// The API with a storefront to tell, the fake one. Like every test host it runs no background
    /// job (ApiFactory), so each test sends by hand.
    /// </summary>
    private WebApplicationFactory<Program> StorefrontHost() => Api.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("Storefront:RevalidateUrl", HookUrl);
        builder.UseSetting("Storefront:RevalidateSecret", Secret);
        builder.ConfigureTestServices(services =>
            services.AddHttpClient(StorefrontNoticeSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _storefront));
    });

    private async Task<HttpClient> SignedInAsync(WebApplicationFactory<Program> host, string email)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestUsers.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private async Task SaveInAsync(WebApplicationFactory<Program> host, Func<AppDbContext, Task> change)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await change(db);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<int> SendDueAsync(WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StorefrontNoticeSender>().SendDueAsync(Ct);
    }

    private Task<List<string>> TagsAsync() =>
        Api.QueryAsync(db => db.Set<StorefrontNotice>().OrderBy(n => n.Tag).Select(n => n.Tag).ToListAsync(Ct));

    private Task ClearAsync() => Api.QueryAsync(db => db.Set<StorefrontNotice>().ExecuteDeleteAsync(Ct));

    /// <summary>The storefront's hook as the sender sees it: what it was sent, and how it answers.</summary>
    private sealed class FakeStorefront : HttpMessageHandler
    {
        public List<(string Url, string? Authorization, string Body)> Requests { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public bool Unreachable { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            if (Unreachable)
            {
                throw new HttpRequestException("No storefront here.");
            }

            return new HttpResponseMessage(Status);
        }
    }
}

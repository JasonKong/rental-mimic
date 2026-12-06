using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary>
/// Auckland and Hamilton are open (see <see cref="AvailabilityTestData.OpenAsync"/>) and the test
/// clock starts on Monday 1 March 2027 at 22:00 in Auckland, so "tomorrow" is Tuesday 2 March.
/// </summary>
public abstract class HoldTestBase(ApiFactory api) : ApiTest(api)
{
    public const string Tomorrow8 = "2027-03-02T08:00";
    public const string Tomorrow17 = "2027-03-02T17:00";

    protected World World { get; private set; } = null!;

    protected Category Excavators { get; private set; } = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        World = await Api.CreateWorldAsync();
        await Api.OpenAsync(World.Auckland);
        await Api.OpenAsync(World.Hamilton);
        Excavators = await Api.CreateCategoryAsync("Excavators");
    }

    protected Task<Product> ProductAsync(string sku = "EXC-17", int turnaroundMinutes = 60, bool isActive = true) =>
        Api.CreateProductAsync(Excavators, sku, $"Mini excavator {sku}", isActive, turnaroundMinutes);

    protected Task<Asset> AssetAsync(Product product, string tag, Branch? branch = null, AssetStatus status = AssetStatus.InService) =>
        Api.CreateAssetAsync(product, branch ?? World.Auckland, tag, status);

    protected static object Hold(
        int branchId, int productId, string startAt = Tomorrow8, string endAt = Tomorrow17, int quantity = 1) =>
        new { branchId, productId, quantity, startAt, endAt };

    protected static async Task<HttpResponseMessage> PostHoldAsync(HttpClient client, object hold, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/availability/holds")
        {
            Content = JsonContent.Create(hold, options: TestJson.Options),
        };
        if (key is not null)
        {
            request.Headers.Add(IdempotencyKeys.HeaderName, key);
        }

        return await client.SendAsync(request, Ct);
    }

    protected Task<List<Booking>> BookingsAsync() =>
        Api.QueryAsync(db => db.Set<Booking>().AsNoTracking().OrderBy(b => b.Id).ToListAsync(Ct));
}

using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;

namespace RentalMimic.IntegrationTests.Transfers;

/// <summary>
/// The order tests' world (see <see cref="OrderTestBase"/>), with a staff member at Hamilton. The
/// clock starts on Monday 1 March 2027 at 22:00 in Auckland. By default a transfer takes
/// Auckland's first mini excavator to Hamilton, sent on Tuesday at 09:00 and due on Wednesday at 12:00.
/// </summary>
public abstract class TransferTestBase(ApiFactory api) : OrderTestBase(api)
{
    public const string HamiltonStaffEmail = "ham.staff@example.test";
    public const string Tuesday9 = "2027-03-02T09:00";
    public const string Wednesday12 = "2027-03-03T12:00";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await Api.CreateUserAsync(HamiltonStaffEmail, UserRole.Staff, homeBranchId: World.Hamilton.Id);
    }

    protected object NewTransfer(
        int? fromBranchId = null,
        int? toBranchId = null,
        string dispatchAt = Tuesday9,
        string arriveAt = Wednesday12,
        string? note = null,
        params int[] assetIds) => new
    {
        fromBranchId = fromBranchId ?? World.Auckland.Id,
        toBranchId = toBranchId ?? World.Hamilton.Id,
        dispatchAt,
        arriveAt,
        assetIds = assetIds.Length == 0 ? [AucklandMinis[0].Id] : assetIds,
        note,
    };

    protected static Task<HttpResponseMessage> PostTransferAsync(HttpClient client, object body, string? key = null) =>
        SendAsync(client, HttpMethod.Post, "/api/transfers", body, key: key);

    protected static async Task<TransferResponse> RequestedAsync(HttpClient client, object body) =>
        await (await PostTransferAsync(client, body)).ReadOkJsonAsync<TransferResponse>(HttpStatusCode.Created);

    protected static async Task<TransferResponse> GetTransferAsync(HttpClient client, int id) =>
        await (await client.GetAsync(new Uri($"/api/transfers/{id}", UriKind.Relative), Ct)).ReadOkJsonAsync<TransferResponse>();

    protected static string IfMatch(TransferResponse transfer) => $"\"{transfer.Version}\"";

    protected static Task<HttpResponseMessage> ActAsync(
        HttpClient client, TransferResponse transfer, string action, object? body = null, string? key = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/transfers/{transfer.Id}/{action}", body, IfMatch(transfer), key);

    protected static async Task<TransferResponse> ActedAsync(HttpClient client, TransferResponse transfer, string action, object? body = null) =>
        await (await ActAsync(client, transfer, action, body)).ReadOkJsonAsync<TransferResponse>();

    protected Task<List<Booking>> TransferBookingsAsync() =>
        Api.QueryAsync(db => db.Set<Booking>().AsNoTracking().Where(b => b.Kind == BookingKind.Transfer).OrderBy(b => b.Id).ToListAsync(Ct));

    protected Task<int> BranchOfAsync(Asset asset) =>
        Api.QueryAsync(db => db.Set<Asset>().Where(a => a.Id == asset.Id).Select(a => a.BranchId).SingleAsync(Ct));

    protected static DateTimeOffset Nz(string local) => new(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromHours(13));
}

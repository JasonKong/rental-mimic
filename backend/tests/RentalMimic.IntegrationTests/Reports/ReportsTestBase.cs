using System.Net;
using RentalMimic.Api.Modules.Reports;
using RentalMimic.IntegrationTests.Billing;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>What the M17 report tests share: the settlement test world, and the week of the test clock (Monday 1 to Sunday 7 March 2027).</summary>
public abstract class ReportsTestBase(ApiFactory api) : BillingTestBase(api)
{
    protected const string Week = "from=2027-03-01&to=2027-03-07";

    protected static Task<HttpResponseMessage> GetReportAsync(HttpClient client, string report, string query) =>
        SendAsync(client, HttpMethod.Get, $"/api/reports/{report}?{query}");

    protected static async Task<UtilisationReportResponse> UtilisationAsync(HttpClient client, string query) =>
        await (await GetReportAsync(client, "utilisation", query)).ReadOkJsonAsync<UtilisationReportResponse>(HttpStatusCode.OK);
}

using System.Net;
using System.Net.Http.Headers;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>The three reports as <c>text/csv</c>: headers, byte-order mark, the same figures as the screen, and no planted formula.</summary>
public sealed class CsvExportTests(ApiFactory api) : ReportsTestBase(api)
{
    private static async Task<(HttpResponseMessage Response, string Text, byte[] Bytes)> CsvAsync(HttpClient client, string report, string query)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/reports/{report}?{query}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/csv"));
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        return (response, System.Text.Encoding.UTF8.GetString(bytes), bytes);
    }

    [Fact]
    public async Task Utilisation_is_an_attachment_with_a_byte_order_mark_and_the_screens_rows()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var query = $"{Week}&branchId={World.Auckland.Id}";

        var (response, text, bytes) = await CsvAsync(admin, "utilisation", query);
        var json = await UtilisationAsync(admin, query);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("utilisation-2027-03-01-to-2027-03-07.csv", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var lines = text.TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Branch code,Branch,SKU,Product,Units,Available unit-days,Hired unit-days,Utilisation", lines[0]);
        Assert.Equal(json.Rows.Items.Count + 1, lines.Length);
        Assert.StartsWith("AKL01,", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revenue_and_receivables_export_what_the_screen_shows()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var revenue = await CsvAsync(admin, "revenue", Week);
        var receivables = await CsvAsync(admin, "receivables", string.Empty);

        Assert.StartsWith("﻿Currency,Section,Name,Invoices,Hire,Charges,Debited,Credited,Revenue,Tax,Written off,Taken,Given back\r\n", revenue.Text, StringComparison.Ordinal);
        Assert.Contains("NZD,Total,,0,0.00,0.00,0.00,0.00,0.00,0.00,0.00,,", revenue.Text, StringComparison.Ordinal);
        Assert.Equal("receivables.csv", receivables.Response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains($",Owing,", receivables.Text, StringComparison.Ordinal);
        Assert.Contains(",621.00\r\n", receivables.Text, StringComparison.Ordinal);
        Assert.Contains(order.Number, receivables.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_customer_named_as_a_formula_cannot_plant_one()
    {
        var customer = await Api.CreateWalkInAsync("=HYPERLINK(\"http://evil.example\",\"Click\")");
        var (staff, _) = await ReturnedAsync(customerId: customer.Id);
        using var guard = staff;
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var (_, text, _) = await CsvAsync(admin, "receivables", string.Empty);

        Assert.Contains("\"'=HYPERLINK(\"\"http://evil.example\"\",\"\"Click\"\")\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(",=HYPERLINK", text, StringComparison.Ordinal);
        Assert.DoesNotContain(",\"=HYPERLINK", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Actor.Staff, HttpStatusCode.Forbidden)]
    [InlineData(Actor.Anonymous, HttpStatusCode.Unauthorized)]
    public async Task A_csv_is_refused_to_whoever_may_not_read_the_report(Actor actor, HttpStatusCode expected)
    {
        using var client = await ClientForAsync(actor);

        Assert.Equal(expected, (await CsvAsync(client, "receivables", string.Empty)).Response.StatusCode);
    }

    [Fact]
    public async Task A_period_over_a_year_is_refused_for_a_csv_too()
    {
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        Assert.Equal(HttpStatusCode.BadRequest, (await CsvAsync(admin, "revenue", "from=2027-01-01&to=2028-01-02")).Response.StatusCode);
    }
}

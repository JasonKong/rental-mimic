using System.Net.Mime;
using System.Text;

namespace RentalMimic.Api.Modules.Reports;

/// <summary>
/// A report as <c>text/csv</c> (M17): the byte-order mark, then the rows written to the response
/// one at a time, as an attachment named for the report and its period.
/// </summary>
internal sealed class CsvResult(string fileName, IEnumerable<IReadOnlyList<CsvCell>> rows) : IResult
{
    public const string ContentType = "text/csv";

    /// <summary>True when the caller asks for CSV: <c>Accept</c> names <c>text/csv</c>.</summary>
    public static bool Wanted(HttpRequest request) =>
        request.GetTypedHeaders().Accept.Any(a => a.MediaType.Equals(ContentType, StringComparison.OrdinalIgnoreCase));

    public async Task ExecuteAsync(HttpContext http)
    {
        var response = http.Response;
        response.ContentType = $"{ContentType}; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers.ContentDisposition = new ContentDisposition { FileName = fileName }.ToString();
        await response.Body.WriteAsync(Encoding.UTF8.GetPreamble(), http.RequestAborted);
        await using var writer = new StreamWriter(response.Body, new UTF8Encoding(false), leaveOpen: true) { NewLine = CsvWriter.LineEnd };
        foreach (var row in rows)
        {
            await writer.WriteAsync(CsvWriter.Row(row).AsMemory(), http.RequestAborted);
        }
    }

    public static string FileName(string report, DateOnly? from, DateOnly? to) =>
        from is { } f && to is { } t ? $"{report}-{f:yyyy-MM-dd}-to-{t:yyyy-MM-dd}.csv" : $"{report}.csv";
}

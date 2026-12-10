using System.Text;

namespace RentalMimic.Api.Modules.Reports;

/// <summary>One cell of a CSV file: text, or a number (an amount, a count) that is written as it is.</summary>
public readonly record struct CsvCell(string Value, bool IsNumber = false)
{
    public static implicit operator CsvCell(string? text) => new(text ?? string.Empty);

    public static CsvCell Number(string text) => new(text, IsNumber: true);

    public static CsvCell Number(int value) => new(value.ToString(System.Globalization.CultureInfo.InvariantCulture), IsNumber: true);
}

/// <summary>
/// CSV (M17), pure. Cells are quoted when they hold a comma, a quote, a line break or a leading or
/// trailing space, with quotes doubled. A text cell that begins with <c>=</c>, <c>+</c>, <c>-</c>,
/// <c>@</c>, a tab or a carriage return gets a single quote put in front, so a spreadsheet does not
/// run a customer's name as a formula. A number is written as it is and never gets the quote.
/// </summary>
public static class CsvWriter
{
    public const string LineEnd = "\r\n";

    private static readonly char[] FormulaStarts = ['=', '+', '-', '@', '\t', '\r'];

    public static string Cell(CsvCell cell)
    {
        var value = cell.Value;
        if (cell.IsNumber)
        {
            return value;
        }

        if (value.Length > 0 && Array.IndexOf(FormulaStarts, value[0]) >= 0)
        {
            value = "'" + value;
        }

        var needsQuotes = value.Length > 0
            && (value.AsSpan().IndexOfAny(",\"\r\n") >= 0 || value[0] == ' ' || value[^1] == ' ');
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <summary>A row with its line end.</summary>
    public static string Row(IEnumerable<CsvCell> cells) => string.Join(',', cells.Select(Cell)) + LineEnd;

    /// <summary>The whole file, byte-order mark first so a spreadsheet opens it as UTF-8.</summary>
    public static byte[] Bytes(IEnumerable<IEnumerable<CsvCell>> rows) =>
        [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(string.Concat(rows.Select(Row)))];
}

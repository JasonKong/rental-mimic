using System.Text;
using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Reports;

namespace RentalMimic.UnitTests.Reports;

/// <summary>The design's M17 CSV rules: quoting, the formula guard, numbers left alone, and a file that reads back.</summary>
public sealed class CsvWriterTests
{
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(2000);

    private static readonly char[] Alphabet = [.. "abc XYZ09,\"\r\n\t=+-@'é中"];

    private static Gen<string> TextGen() =>
        Gen.Choose(0, 12).SelectMany(n => Gen.ArrayOf(Gen.Elements(Alphabet), n).Select(chars => new string(chars)));

    private static Gen<List<string>> RowGen() => Gen.Choose(1, 6).SelectMany(n => Gen.ArrayOf(TextGen(), n).Select(a => a.ToList()));

    /// <summary>A small RFC 4180 reader: each cell with whether it was quoted.</summary>
    private static List<(string Value, bool Quoted)> ReadRow(string row)
    {
        Assert.EndsWith("\r\n", row, StringComparison.Ordinal);
        var cells = new List<(string, bool)>();
        var text = row[..^2];
        var i = 0;
        while (true)
        {
            var sb = new StringBuilder();
            var quoted = i < text.Length && text[i] == '"';
            if (quoted)
            {
                i++;
                while (true)
                {
                    if (text[i] == '"' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        sb.Append('"');
                        i += 2;
                    }
                    else if (text[i] == '"')
                    {
                        i++;
                        break;
                    }
                    else
                    {
                        sb.Append(text[i++]);
                    }
                }
            }
            else
            {
                while (i < text.Length && text[i] != ',')
                {
                    sb.Append(text[i++]);
                }
            }

            cells.Add((sb.ToString(), quoted));
            if (i >= text.Length)
            {
                return cells;
            }

            Assert.Equal(',', text[i++]);
        }
    }

    private static string Guarded(string text) => text.Length > 0 && "=+-@\t\r".Contains(text[0], StringComparison.Ordinal) ? "'" + text : text;

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\r\nlines", "\"two\r\nlines\"")]
    [InlineData(" lead", "\" lead\"")]
    [InlineData("trail ", "\"trail \"")]
    [InlineData("=HYPERLINK(\"http://evil.example\")", "\"'=HYPERLINK(\"\"http://evil.example\"\")\"")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    public void Text_is_quoted_and_guarded_as_the_design_says(string text, string expected) =>
        Assert.Equal(expected, CsvWriter.Cell(text));

    [Fact]
    public void A_negative_number_is_not_text_and_gets_no_quote()
    {
        Assert.Equal("-12.50", CsvWriter.Cell(CsvCell.Number("-12.50")));
    }

    [Fact]
    public void A_file_starts_with_the_byte_order_mark_and_every_row_ends_with_crlf()
    {
        var bytes = CsvWriter.Bytes([["a", "b"], ["1", "2"]]);

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("a,b\r\n1,2\r\n", Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public void Reading_a_row_back_gives_the_cells_apart_from_the_one_added_quote()
    {
        Prop.ForAll(RowGen().ToArbitrary(), cells =>
            ReadRow(CsvWriter.Row(cells.Select(c => (CsvCell)c))).Select(c => c.Value).SequenceEqual(cells.Select(Guarded))).Check(Runs);
    }

    [Fact]
    public void No_unquoted_text_cell_starts_with_a_formula_character_and_no_cell_ever_does_after_the_guard()
    {
        Prop.ForAll(RowGen().ToArbitrary(), cells =>
            ReadRow(CsvWriter.Row(cells.Select(c => (CsvCell)c)))
                .All(c => c.Value.Length == 0 || !"=+-@\t\r".Contains(c.Value[0], StringComparison.Ordinal))).Check(Runs);
    }

    [Fact]
    public void A_row_has_exactly_one_line_end_outside_quotes()
    {
        Prop.ForAll(RowGen().ToArbitrary(), cells => ReadRow(CsvWriter.Row(cells.Select(c => (CsvCell)c))).Count == cells.Count).Check(Runs);
    }
}

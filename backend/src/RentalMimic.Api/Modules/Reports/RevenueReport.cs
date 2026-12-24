using System.ComponentModel;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Reports;

/// <summary>
/// What was invoiced, before tax, what debit notes issued in the period added (M22) and what credit
/// notes took back (M21): revenue is invoiced and added less taken back, and tax follows. Amounts are
/// decimal text with two places.
/// </summary>
public sealed record RevenueFigures(int Invoices, string Hire, string Charges, string Debited, string Credited, string Revenue, string Tax, string WrittenOff);

public sealed record RevenueMonth(string Month, RevenueFigures Figures);

public sealed record RevenueBranch(int BranchId, string BranchCode, string BranchName, RevenueFigures Figures);

/// <summary>Hire net of discount, by the category the invoice recorded; "Not recorded" for an invoice made before M17.</summary>
public sealed record RevenueCategory(string Category, string Hire);

public sealed record RevenueChargeType(string Type, string Net);

/// <summary>Money taken and given back at the branch with one method, by the date of the payment.</summary>
public sealed record RevenueMethod(string Method, string Taken, string GivenBack);

/// <summary>One currency's block: money is never added across currencies.</summary>
public sealed record RevenueCurrencyBlock(
    Currency Currency,
    RevenueFigures Totals,
    IReadOnlyList<RevenueMonth> Months,
    IReadOnlyList<RevenueBranch> Branches,
    IReadOnlyList<RevenueCategory> Categories,
    IReadOnlyList<RevenueChargeType> Charges,
    IReadOnlyList<RevenueMethod> Payments);

public sealed record RevenueReportResponse(DateOnly From, DateOnly To, IReadOnlyList<RevenueCurrencyBlock> Currencies);

/// <summary>
/// Revenue (M17): what was invoiced in the period, by month of issue at the branch, by branch, by
/// category and by charge type, with the money taken at the branch. Read from the invoices, which
/// copy what they need, so nothing changed later alters a past month.
/// </summary>
internal static class RevenueReport
{
    public const string NotRecorded = "Not recorded";

    public static async Task<Results<Ok<RevenueReportResponse>, ProblemHttpResult, ValidationProblem, CsvResult>> GetAsync(
        [Description("First day, yyyy-MM-dd, in the branch's time zone.")] DateOnly? from,
        [Description("Last day, yyyy-MM-dd, included.")] DateOnly? to,
        [Description("Only this branch; otherwise every branch the caller may read.")] int? branchId,
        AppDbContext db,
        ClaimsPrincipal user,
        HttpContext http,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (ReportScope.CheckPeriod(from, to) is { } invalid)
        {
            return invalid;
        }

        var (branches, problem) = await ReportScope.BranchesAsync(db, user, branchId, ct);
        if (branches is null)
        {
            return (ProblemHttpResult)problem!;
        }

        var report = await BuildAsync(db, branches, from!.Value, to!.Value, ct);
        return CsvResult.Wanted(http.Request)
            ? new CsvResult(CsvResult.FileName("revenue", from, to), CsvRows(report))
            : TypedResults.Ok(report);
    }

    /// <summary>The screen's figures as one table: a row for each total, month, branch, category, charge type and payment method.</summary>
    private static IEnumerable<IReadOnlyList<CsvCell>> CsvRows(RevenueReportResponse report)
    {
        yield return ["Currency", "Section", "Name", "Invoices", "Hire", "Charges", "Debited", "Credited", "Revenue", "Tax", "Written off", "Taken", "Given back"];
        foreach (var block in report.Currencies)
        {
            var currency = block.Currency.ToString();
            yield return FiguresRow(currency, "Total", string.Empty, block.Totals);
            foreach (var m in block.Months)
            {
                yield return FiguresRow(currency, "Month", m.Month, m.Figures);
            }

            foreach (var b in block.Branches)
            {
                yield return FiguresRow(currency, "Branch", b.BranchCode, b.Figures);
            }

            foreach (var c in block.Categories)
            {
                yield return [currency, "Category", c.Category, string.Empty, CsvCell.Number(c.Hire), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty];
            }

            foreach (var c in block.Charges)
            {
                yield return [currency, "Charge", c.Type, string.Empty, string.Empty, CsvCell.Number(c.Net), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty];
            }

            foreach (var p in block.Payments)
            {
                yield return [currency, "Payment", p.Method, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, CsvCell.Number(p.Taken), CsvCell.Number(p.GivenBack)];
            }
        }
    }

    private static CsvCell[] FiguresRow(string currency, string section, string name, RevenueFigures f) =>
    [
        currency, section, name, CsvCell.Number(f.Invoices), CsvCell.Number(f.Hire), CsvCell.Number(f.Charges),
        CsvCell.Number(f.Debited), CsvCell.Number(f.Credited), CsvCell.Number(f.Revenue), CsvCell.Number(f.Tax), CsvCell.Number(f.WrittenOff), string.Empty, string.Empty,
    ];

    internal static async Task<RevenueReportResponse> BuildAsync(
        AppDbContext db, IReadOnlyList<ReportBranch> branches, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var blocks = new List<RevenueCurrencyBlock>();
        foreach (var group in branches.GroupBy(b => b.Currency).OrderBy(g => g.Key))
        {
            var invoices = new List<Row>();
            var payments = new List<PaymentRow>();
            foreach (var branch in group)
            {
                var period = ReportScope.PeriodAt(branch, from, to);
                var zone = TimeZoneInfo.FindSystemTimeZoneById(branch.TimeZoneId);
                var found = await db.Invoices().AsNoTracking()
                    .Where(i => i.BranchCode == branch.Code && i.IssuedAt >= period.Start && i.IssuedAt < period.End)
                    .Select(i => new { i.IssuedAt, i.Subtotal, i.ChargesNet, i.HireTax, i.ChargesTax, i.WrittenOff, i.Lines, i.ChargeLines })
                    .ToListAsync(ct);
                invoices.AddRange(found.Select(i => new Row(
                    branch, MonthOf(i.IssuedAt, zone), 1, i.Subtotal, i.ChargesNet, 0m, 0m, i.HireTax + i.ChargesTax, i.WrittenOff,
                    i.Lines, i.ChargeLines, null, [])));

                // A credit or debit note counts in the month it is issued, so a past month never changes.
                var credits = await (
                    from n in db.CreditNotes().AsNoTracking()
                    join i in db.Invoices().AsNoTracking() on n.InvoiceId equals i.Id
                    where i.BranchCode == branch.Code && n.IssuedAt >= period.Start && n.IssuedAt < period.End
                    select new
                    {
                        InvoiceId = i.Id, n.IssuedAt, n.HireNet, n.ChargesNet, n.HireTax, n.ChargesTax, Note = n.Lines, i.Lines, i.ChargeLines,
                    }).ToListAsync(ct);
                var debits = await (
                    from n in db.DebitNotes().AsNoTracking()
                    join i in db.Invoices().AsNoTracking() on n.InvoiceId equals i.Id
                    join c in db.CreditNotes().AsNoTracking() on n.ReversesCreditNoteId equals c.Id into reversed
                    from credit in reversed.DefaultIfEmpty()
                    where i.BranchCode == branch.Code && n.IssuedAt >= period.Start && n.IssuedAt < period.End
                    select new
                    {
                        InvoiceId = i.Id, n.IssuedAt, n.HireNet, n.ChargesNet, n.HireTax, n.ChargesTax, Note = n.Lines, i.Lines, i.ChargeLines,
                        Reversed = credit.Lines,
                    }).ToListAsync(ct);

                // A credit note can take from a line a debit note added, so its type is looked up there too.
                var credited = credits.Select(c => c.InvoiceId).Concat(debits.Where(d => d.Reversed != null).Select(d => d.InvoiceId)).Distinct().ToList();
                var added = (await db.DebitNotes().AsNoTracking()
                        .Where(n => credited.Contains(n.InvoiceId) && n.ReversesCreditNoteId == null)
                        .OrderBy(n => n.Id)
                        .Select(n => new { n.InvoiceId, n.Lines })
                        .ToListAsync(ct))
                    .SelectMany(n => OrderJson.Read<List<DebitNoteLine>>(n.Lines).Select(l => (n.InvoiceId, Type: l.Type!.Value)))
                    .ToLookup(l => l.InvoiceId, l => l.Type);
                invoices.AddRange(credits.Select(n => new Row(
                    branch, MonthOf(n.IssuedAt, zone), 0, 0m, 0m, 0m, n.HireNet + n.ChargesNet, -(n.HireTax + n.ChargesTax), 0m,
                    n.Lines, n.ChargeLines, n.Note, [.. added[n.InvoiceId]])));
                invoices.AddRange(debits.Select(n => new Row(
                    branch, MonthOf(n.IssuedAt, zone), 0, 0m, 0m, n.HireNet + n.ChargesNet, 0m, n.HireTax + n.ChargesTax, 0m,
                    n.Lines, n.ChargeLines, n.Reversed ?? n.Note, [.. added[n.InvoiceId]])));
                payments.AddRange(await (
                    from p in db.OrderPayments().AsNoTracking()
                    join o in db.Orders().AsNoTracking() on p.OrderId equals o.Id
                    where o.BranchId == branch.Id && p.At >= period.Start && p.At < period.End
                    select new PaymentRow(p.Method, p.Kind, p.Amount)).ToListAsync(ct));
            }

            blocks.Add(BuildBlock(group.Key, invoices, payments));
        }

        return new RevenueReportResponse(from, to, blocks);
    }

    /// <summary>
    /// An invoice (<c>Count</c> 1), or a credit or debit note (0) with the lines it moves in
    /// <c>Note</c>, the invoice's in <c>Lines</c> and <c>ChargeLines</c> and the types of the lines
    /// debit notes added in <c>Added</c>, for the category and the charge type. A reversal carries
    /// the lines of the credit note it takes back.
    /// </summary>
    private sealed record Row(
        ReportBranch Branch, string Month, int Count, decimal Hire, decimal Charges, decimal Debited, decimal Credited, decimal Tax, decimal WrittenOff,
        string Lines, string ChargeLines, string? Note, ChargeType[] Added);

    private sealed record PaymentRow(PaymentMethod Method, PaymentKind Kind, decimal Amount);

    internal static string MonthOf(DateTimeOffset instant, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static RevenueFigures Figures(IReadOnlyCollection<Row> rows) => new(
        rows.Sum(r => r.Count),
        Format(rows.Sum(r => r.Hire)),
        Format(rows.Sum(r => r.Charges)),
        Format(rows.Sum(r => r.Debited)),
        Format(rows.Sum(r => r.Credited)),
        Format(rows.Sum(r => r.Hire + r.Charges + r.Debited - r.Credited)),
        Format(rows.Sum(r => r.Tax)),
        Format(rows.Sum(r => r.WrittenOff)));

    private static string Format(decimal amount) => Amounts.Format(amount);

    private static RevenueCurrencyBlock BuildBlock(Currency currency, List<Row> invoices, List<PaymentRow> payments)
    {
        var categories = new Dictionary<string, decimal>();
        var charges = new Dictionary<ChargeType, decimal>();
        foreach (var note in invoices.Where(i => i.Note is not null))
        {
            var sign = note.Credited > 0m ? -1m : 1m;
            var hire = OrderJson.Read<List<InvoiceLine>>(note.Lines);
            List<ChargeType> billed = [.. OrderJson.Read<List<InvoiceCharge>>(note.ChargeLines).Select(c => c.Type), .. note.Added];

            // A credit note and its reversal name the invoice's lines; more charges carry their own type.
            using var lines = System.Text.Json.JsonDocument.Parse(note.Note!);
            if (lines.RootElement[0].TryGetProperty("kind", out _))
            {
                foreach (var line in OrderJson.Read<List<CreditNoteLine>>(note.Note!))
                {
                    var net = sign * decimal.Parse(line.Net.Amount, CultureInfo.InvariantCulture);
                    if (line.Kind == CreditLineKind.Hire)
                    {
                        var category = hire[line.Index].Category;
                        var name = string.IsNullOrWhiteSpace(category) ? NotRecorded : category;
                        categories[name] = categories.GetValueOrDefault(name) + net;
                    }
                    else
                    {
                        charges[billed[line.Index]] = charges.GetValueOrDefault(billed[line.Index]) + net;
                    }
                }
            }
            else
            {
                foreach (var line in OrderJson.Read<List<DebitNoteLine>>(note.Note!))
                {
                    var type = line.Type!.Value;
                    charges[type] = charges.GetValueOrDefault(type) + decimal.Parse(line.Net.Amount, CultureInfo.InvariantCulture);
                }
            }
        }

        foreach (var invoice in invoices.Where(i => i.Note is null))
        {
            foreach (var line in OrderJson.Read<List<InvoiceLine>>(invoice.Lines))
            {
                var name = string.IsNullOrWhiteSpace(line.Category) ? NotRecorded : line.Category;
                categories[name] = categories.GetValueOrDefault(name) + decimal.Parse(line.Net.Amount, CultureInfo.InvariantCulture);
            }

            foreach (var charge in OrderJson.Read<List<InvoiceCharge>>(invoice.ChargeLines))
            {
                charges[charge.Type] = charges.GetValueOrDefault(charge.Type) + decimal.Parse(charge.Net.Amount, CultureInfo.InvariantCulture);
            }
        }

        return new RevenueCurrencyBlock(
            currency,
            Figures(invoices),
            [.. invoices.GroupBy(i => i.Month).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new RevenueMonth(g.Key, Figures([.. g])))],
            [.. invoices.GroupBy(i => i.Branch).OrderBy(g => g.Key.Code, StringComparer.Ordinal)
                .Select(g => new RevenueBranch(g.Key.Id, g.Key.Code, g.Key.Name, Figures([.. g])))],
            [.. categories.OrderBy(c => c.Key == NotRecorded).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => new RevenueCategory(c.Key, Format(c.Value)))],
            [.. charges.OrderBy(c => c.Key).Select(c => new RevenueChargeType(c.Key.ToString(), Format(c.Value)))],
            [.. payments.GroupBy(p => p.Method).OrderBy(g => g.Key).Select(g => new RevenueMethod(
                g.Key.ToString(),
                Format(g.Where(p => p.Kind == PaymentKind.Payment).Sum(p => p.Amount)),
                Format(g.Where(p => p.Kind == PaymentKind.Refund).Sum(p => p.Amount))))]);
    }
}

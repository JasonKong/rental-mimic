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

/// <summary>What was invoiced, before tax, with the tax beside it. Amounts are decimal text with two places.</summary>
public sealed record RevenueFigures(int Invoices, string Hire, string Charges, string Revenue, string Tax, string WrittenOff);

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
        yield return ["Currency", "Section", "Name", "Invoices", "Hire", "Charges", "Revenue", "Tax", "Written off", "Taken", "Given back"];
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
                yield return [currency, "Category", c.Category, string.Empty, CsvCell.Number(c.Hire), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty];
            }

            foreach (var c in block.Charges)
            {
                yield return [currency, "Charge", c.Type, string.Empty, string.Empty, CsvCell.Number(c.Net), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty];
            }

            foreach (var p in block.Payments)
            {
                yield return [currency, "Payment", p.Method, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, CsvCell.Number(p.Taken), CsvCell.Number(p.GivenBack)];
            }
        }
    }

    private static CsvCell[] FiguresRow(string currency, string section, string name, RevenueFigures f) =>
    [
        currency, section, name, CsvCell.Number(f.Invoices), CsvCell.Number(f.Hire), CsvCell.Number(f.Charges),
        CsvCell.Number(f.Revenue), CsvCell.Number(f.Tax), CsvCell.Number(f.WrittenOff), string.Empty, string.Empty,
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
                    branch, MonthOf(i.IssuedAt, zone), i.Subtotal, i.ChargesNet, i.HireTax + i.ChargesTax, i.WrittenOff, i.Lines, i.ChargeLines)));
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

    private sealed record Row(ReportBranch Branch, string Month, decimal Hire, decimal Charges, decimal Tax, decimal WrittenOff, string Lines, string ChargeLines);

    private sealed record PaymentRow(PaymentMethod Method, PaymentKind Kind, decimal Amount);

    internal static string MonthOf(DateTimeOffset instant, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static RevenueFigures Figures(IReadOnlyCollection<Row> rows) => new(
        rows.Count,
        Format(rows.Sum(r => r.Hire)),
        Format(rows.Sum(r => r.Charges)),
        Format(rows.Sum(r => r.Hire + r.Charges)),
        Format(rows.Sum(r => r.Tax)),
        Format(rows.Sum(r => r.WrittenOff)));

    private static string Format(decimal amount) => Amounts.Format(amount);

    private static RevenueCurrencyBlock BuildBlock(Currency currency, List<Row> invoices, List<PaymentRow> payments)
    {
        var categories = new Dictionary<string, decimal>();
        var charges = new Dictionary<ChargeType, decimal>();
        foreach (var invoice in invoices)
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

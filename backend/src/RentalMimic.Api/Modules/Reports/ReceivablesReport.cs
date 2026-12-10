using System.ComponentModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Reports;

/// <summary>The age of a debt, in the design's four buckets.</summary>
public enum AgeBucket
{
    Days0To7,
    Days8To30,
    Days31To60,
    Over60,
}

/// <summary>Age buckets, pure: 0 to 7, 8 to 30, 31 to 60 and over 60 days.</summary>
public static class AgeBuckets
{
    public static AgeBucket Of(int days) => days switch
    {
        <= 7 => AgeBucket.Days0To7,
        <= 30 => AgeBucket.Days8To30,
        <= 60 => AgeBucket.Days31To60,
        _ => AgeBucket.Over60,
    };
}

/// <summary>Owing: a returned or out order with a balance. WrittenOff: a closed order whose balance was written off.</summary>
public enum ReceivableKind
{
    Owing,
    WrittenOff,
}

public sealed record ReceivableRow(
    int OrderId,
    string OrderNumber,
    OrderStatus Status,
    ReceivableKind Kind,
    int CustomerId,
    string CustomerCode,
    string CustomerName,
    int BranchId,
    string BranchCode,
    string BranchName,
    Currency Currency,
    DateOnly Since,
    int AgeDays,
    AgeBucket Bucket,
    string Balance);

public sealed record ReceivableBucketTotal(AgeBucket Bucket, int Orders, string Balance);

/// <summary>One currency's totals, over every row and not only the page.</summary>
public sealed record ReceivablesCurrencyTotals(Currency Currency, int Orders, string Balance, IReadOnlyList<ReceivableBucketTotal> Buckets);

public sealed record ReceivablesReportResponse(
    DateOnly Today, IReadOnlyList<ReceivablesCurrencyTotals> Totals, PagedResult<ReceivableRow> Rows);

/// <summary>
/// Receivables (M17): orders returned or out with a balance above zero, and closed orders that were
/// written off, oldest debt first. The balance is read through <see cref="SettlementViews"/>, the
/// code behind the settlement endpoint, so the report and the order page agree.
/// </summary>
internal static class ReceivablesReport
{
    public const int PageSize = 100;

    public static async Task<Results<Ok<ReceivablesReportResponse>, ProblemHttpResult, CsvResult>> GetAsync(
        [Description("Only this branch; otherwise every branch the caller may read.")] int? branchId,
        [Description("Page number, from 1.")] int? page,
        AppDbContext db,
        ClaimsPrincipal user,
        TimeProvider time,
        HttpContext http,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (branches, problem) = await ReportScope.BranchesAsync(db, user, branchId, ct);
        if (branches is null)
        {
            return (ProblemHttpResult)problem!;
        }

        var rows = await RowsAsync(db, branches, time.GetUtcNow(), ct);
        if (CsvResult.Wanted(http.Request))
        {
            return new CsvResult(CsvResult.FileName("receivables", null, null), CsvRows(rows));
        }

        var (p, _) = Paging.Normalize(page, PageSize);
        var today = branches.Count == 0 ? DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime) : BranchRules.LocalDate(time.GetUtcNow(), branches[0].TimeZoneId);
        return TypedResults.Ok(new ReceivablesReportResponse(
            today,
            TotalsOf(rows),
            new PagedResult<ReceivableRow>([.. rows.Skip((p - 1) * PageSize).Take(PageSize).Select(r => r.Row)], p, PageSize, rows.Count)));
    }

    private static IEnumerable<IReadOnlyList<CsvCell>> CsvRows(IReadOnlyList<Line> rows)
    {
        yield return ["Order", "Status", "Kind", "Customer code", "Customer", "Branch", "Currency", "Since", "Age days", "Age bucket", "Balance"];
        foreach (var line in rows)
        {
            var r = line.Row;
            yield return
            [
                r.OrderNumber, r.Status.ToString(), r.Kind.ToString(), r.CustomerCode, r.CustomerName, r.BranchCode,
                r.Currency.ToString(), r.Since.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                CsvCell.Number(r.AgeDays), r.Bucket.ToString(), CsvCell.Number(r.Balance),
            ];
        }
    }

    internal sealed record Line(ReceivableRow Row, decimal Amount);

    internal static async Task<List<Line>> RowsAsync(AppDbContext db, IReadOnlyList<ReportBranch> branches, DateTimeOffset now, CancellationToken ct)
    {
        var lines = new List<Line>();
        foreach (var branch in branches)
        {
            var today = BranchRules.LocalDate(now, branch.TimeZoneId);
            var open = await db.Orders().AsNoTracking()
                .Where(o => o.BranchId == branch.Id && (o.Status == OrderStatus.Returned || o.Status == OrderStatus.OnRent))
                .ToListAsync(ct);
            foreach (var order in open)
            {
                var figures = await SettlementViews.FiguresAsync(db, order, ct);
                if (figures.Balance > 0m)
                {
                    var since = BranchRules.LocalDate(order.ActualReturnAt ?? order.ReturnAt, branch.TimeZoneId);
                    lines.Add(await LineAsync(db, order, branch, ReceivableKind.Owing, since, today, figures.Balance, ct));
                }
            }

            var writtenOff = await (
                from i in db.Invoices().AsNoTracking()
                join o in db.Orders().AsNoTracking() on i.OrderId equals o.Id
                where o.BranchId == branch.Id && i.WrittenOff > 0m
                select new { Order = o, i.WrittenOff }).ToListAsync(ct);
            foreach (var item in writtenOff)
            {
                var since = BranchRules.LocalDate(item.Order.ActualReturnAt ?? item.Order.ReturnAt, branch.TimeZoneId);
                lines.Add(await LineAsync(db, item.Order, branch, ReceivableKind.WrittenOff, since, today, item.WrittenOff, ct));
            }
        }

        return [.. lines.OrderByDescending(l => l.Row.AgeDays).ThenBy(l => l.Row.OrderNumber, StringComparer.Ordinal)];
    }

    private static async Task<Line> LineAsync(
        AppDbContext db, Order order, ReportBranch branch, ReceivableKind kind, DateOnly since, DateOnly today, decimal amount, CancellationToken ct)
    {
        var customer = await db.Set<Customer>().AsNoTracking().Where(c => c.Id == order.CustomerId).Select(c => new { c.Id, c.Code, c.Name }).SingleAsync(ct);
        var age = Math.Max(0, today.DayNumber - since.DayNumber);
        return new Line(
            new ReceivableRow(
                order.Id, order.Number, order.Status, kind, customer.Id, customer.Code, customer.Name, branch.Id, branch.Code, branch.Name,
                branch.Currency, since, age, AgeBuckets.Of(age), Amounts.Format(amount)),
            amount);
    }

    internal static List<ReceivablesCurrencyTotals> TotalsOf(IReadOnlyList<Line> rows) =>
        [.. rows.GroupBy(r => r.Row.Currency).OrderBy(g => g.Key).Select(g => new ReceivablesCurrencyTotals(
            g.Key,
            g.Count(),
            Amounts.Format(g.Sum(r => r.Amount)),
            [.. Enum.GetValues<AgeBucket>().Select(b => new ReceivableBucketTotal(
                b, g.Count(r => r.Row.Bucket == b), Amounts.Format(g.Where(r => r.Row.Bucket == b).Sum(r => r.Amount))))]))];
}

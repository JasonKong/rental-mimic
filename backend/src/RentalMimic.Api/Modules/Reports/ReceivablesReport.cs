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
using RentalMimic.Api.Modules.Payments;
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

/// <summary>
/// Owing: a returned or out order with a balance. WrittenOff: a closed order with an amount still
/// written off. RefundDue: a closed order the branch owes money after a credit note (M21).
/// </summary>
public enum ReceivableKind
{
    Owing,
    WrittenOff,
    RefundDue,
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

/// <summary>What one currency's branches owe customers, over every such order.</summary>
public sealed record RefundDueTotal(Currency Currency, int Orders, string Amount);

/// <summary><c>rows</c> and <c>totals</c> are what customers owe; <c>refundsDue</c> what is owed to them, oldest first.</summary>
public sealed record ReceivablesReportResponse(
    DateOnly Today,
    IReadOnlyList<ReceivablesCurrencyTotals> Totals,
    PagedResult<ReceivableRow> Rows,
    IReadOnlyList<ReceivableRow> RefundsDue,
    IReadOnlyList<RefundDueTotal> RefundTotals);

/// <summary>
/// Receivables (M17): orders returned or out with a balance above zero, and closed orders that were
/// written off, oldest debt first; and, apart, closed orders the branch owes money (M21). The balance is read through <see cref="SettlementViews"/>, the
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

        var due = rows.Where(r => r.Row.Kind == ReceivableKind.RefundDue).ToList();
        rows = [.. rows.Where(r => r.Row.Kind != ReceivableKind.RefundDue)];
        var (p, _) = Paging.Normalize(page, PageSize);
        var today = branches.Count == 0 ? DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime) : BranchRules.LocalDate(time.GetUtcNow(), branches[0].TimeZoneId);
        return TypedResults.Ok(new ReceivablesReportResponse(
            today,
            TotalsOf(rows),
            new PagedResult<ReceivableRow>([.. rows.Skip((p - 1) * PageSize).Take(PageSize).Select(r => r.Row)], p, PageSize, rows.Count),
            [.. due.Select(r => r.Row)],
            [.. due.GroupBy(r => r.Row.Currency).OrderBy(g => g.Key)
                .Select(g => new RefundDueTotal(g.Key, g.Count(), Amounts.Format(g.Sum(r => r.Amount))))]));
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
        var customers = await db.Set<Customer>().AsNoTracking().Select(c => new { c.Id, c.Code, c.Name }).ToDictionaryAsync(c => c.Id, ct);
        var lines = new List<Line>();
        foreach (var branch in branches)
        {
            var today = BranchRules.LocalDate(now, branch.TimeZoneId);
            ReceivableRow Row(
                int orderId, string number, OrderStatus status, ReceivableKind kind, int customerId, DateTimeOffset since, decimal amount)
            {
                var customer = customers[customerId];
                var date = BranchRules.LocalDate(since, branch.TimeZoneId);
                var age = Math.Max(0, today.DayNumber - date.DayNumber);
                return new ReceivableRow(
                    orderId, number, status, kind, customerId, customer.Code, customer.Name, branch.Id, branch.Code, branch.Name,
                    branch.Currency, date, age, AgeBuckets.Of(age), Amounts.Format(amount));
            }

            // The balance is SettlementCalculator's, as the settlement endpoint reads it, but for
            // every order at once: one query for each kind of figure, not one for each order.
            var open = db.Orders().AsNoTracking()
                .Where(o => o.BranchId == branch.Id && (o.Status == OrderStatus.Returned || o.Status == OrderStatus.OnRent));
            var orders = await open
                .Select(o => new { o.Id, o.Number, o.Status, o.CustomerId, o.Total, Since = o.ActualReturnAt ?? o.ReturnAt })
                .ToListAsync(ct);
            var charges = await (
                from c in db.OrderCharges().AsNoTracking()
                join o in open on c.OrderId equals o.Id
                group c.Total by c.OrderId into g
                select new { OrderId = g.Key, Total = g.Sum() }).ToDictionaryAsync(x => x.OrderId, x => x.Total, ct);
            var deposits = await (
                from p in db.Payments().AsNoTracking()
                join o in open on p.OrderId equals o.Id
                where p.Status == PaymentStatus.Paid
                select new { p.OrderId, p.Amount }).ToDictionaryAsync(x => x.OrderId, x => x.Amount, ct);
            var branchMoney = await (
                from p in db.OrderPayments().AsNoTracking()
                join o in open on p.OrderId equals o.Id
                group p.Amount by new { p.OrderId, p.Kind } into g
                select new { g.Key.OrderId, g.Key.Kind, Total = g.Sum() }).ToListAsync(ct);
            var taken = branchMoney.Where(m => m.Kind == PaymentKind.Payment).ToDictionary(m => m.OrderId, m => m.Total);
            var givenBack = branchMoney.Where(m => m.Kind == PaymentKind.Refund).ToDictionary(m => m.OrderId, m => m.Total);
            foreach (var order in orders)
            {
                var balance = SettlementCalculator.Balance(new SettlementInput(
                    order.Total,
                    charges.TryGetValue(order.Id, out var charged) ? [charged] : [],
                    deposits.GetValueOrDefault(order.Id),
                    taken.GetValueOrDefault(order.Id),
                    givenBack.GetValueOrDefault(order.Id)));
                if (balance > 0m)
                {
                    lines.Add(new Line(Row(order.Id, order.Number, order.Status, ReceivableKind.Owing, order.CustomerId, order.Since, balance), balance));
                }
            }

            // A written-off amount shrinks by what was credited since. A debit note can leave money
            // owing again, and a credit note money to give back, until it is paid or refunded.
            var writtenOff = await (
                from i in db.Invoices().AsNoTracking()
                join o in db.Orders().AsNoTracking() on i.OrderId equals o.Id
                where o.BranchId == branch.Id && i.WrittenOff > 0m
                    && !db.CreditNotes().Any(n => n.InvoiceId == i.Id) && !db.DebitNotes().Any(n => n.InvoiceId == i.Id)
                select new { o.Id, o.Number, o.Status, o.CustomerId, Since = o.ActualReturnAt ?? o.ReturnAt, i.WrittenOff }).ToListAsync(ct);
            lines.AddRange(writtenOff.Select(w =>
                new Line(Row(w.Id, w.Number, w.Status, ReceivableKind.WrittenOff, w.CustomerId, w.Since, w.WrittenOff), w.WrittenOff)));

            var noted = await (
                from i in db.Invoices().AsNoTracking()
                join o in db.Orders().AsNoTracking() on i.OrderId equals o.Id
                where o.BranchId == branch.Id
                    && (db.CreditNotes().Any(n => n.InvoiceId == i.Id) || db.DebitNotes().Any(n => n.InvoiceId == i.Id))
                select new
                {
                    o.Id, o.Number, o.Status, o.CustomerId, Since = o.ActualReturnAt ?? o.ReturnAt, i.WrittenOff,
                    Credited = db.CreditNotes()
                        .Where(n => n.InvoiceId == i.Id && !db.DebitNotes().Any(d => d.ReversesCreditNoteId == n.Id))
                        .Sum(n => n.Total),
                    CreditedAt = db.CreditNotes().Where(n => n.InvoiceId == i.Id).Max(n => (DateTimeOffset?)n.IssuedAt),
                    Debited = db.DebitNotes().Where(n => n.InvoiceId == i.Id && n.ReversesCreditNoteId == null).Sum(n => n.Total),
                    DebitedAt = db.DebitNotes().Where(n => n.InvoiceId == i.Id).Max(n => (DateTimeOffset?)n.IssuedAt),
                    PaidSince = db.OrderPayments().Where(p => p.OrderId == o.Id && p.Kind == PaymentKind.Payment).Sum(p => p.Amount)
                        - i.PaidAtBranch,
                    RefundedSince = db.OrderPayments().Where(p => p.OrderId == o.Id && p.Kind == PaymentKind.Refund).Sum(p => p.Amount)
                        - i.RefundedAtBranch,
                }).ToListAsync(ct);
            foreach (var order in noted)
            {
                var still = SettlementCalculator.WrittenOff(order.WrittenOff, order.Credited);
                var balance = order.WrittenOff + order.Debited - order.Credited - order.PaidSince + order.RefundedSince - still;
                if (still > 0m)
                {
                    lines.Add(new Line(Row(order.Id, order.Number, order.Status, ReceivableKind.WrittenOff, order.CustomerId, order.Since, still), still));
                }

                if (balance > 0m)
                {
                    lines.Add(new Line(Row(order.Id, order.Number, order.Status, ReceivableKind.Owing, order.CustomerId, order.DebitedAt ?? order.Since, balance), balance));
                }
                else if (balance < 0m)
                {
                    lines.Add(new Line(Row(order.Id, order.Number, order.Status, ReceivableKind.RefundDue, order.CustomerId, order.CreditedAt ?? order.Since, -balance), -balance));
                }
            }
        }

        return [.. lines.OrderByDescending(l => l.Row.AgeDays).ThenBy(l => l.Row.OrderNumber, StringComparer.Ordinal)];
    }

    internal static List<ReceivablesCurrencyTotals> TotalsOf(IReadOnlyList<Line> rows) =>
        [.. rows.GroupBy(r => r.Row.Currency).OrderBy(g => g.Key).Select(g => new ReceivablesCurrencyTotals(
            g.Key,
            g.Count(),
            Amounts.Format(g.Sum(r => r.Amount)),
            [.. Enum.GetValues<AgeBucket>().Select(b => new ReceivableBucketTotal(
                b, g.Count(r => r.Row.Bucket == b), Amounts.Format(g.Where(r => r.Row.Bucket == b).Sum(r => r.Amount))))]))];
}

using System.ComponentModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Reports;

/// <summary>
/// The repairs closed in the period: how many (and how many ended in retirement), the days the
/// units were out, what they cost, what customers were charged for damage and what was not
/// recovered. Amounts are decimal text with two places, before tax.
/// </summary>
public sealed record RepairFigures(int Repairs, int Retired, int DaysOut, string Cost, string Charged, string NotRecovered);

/// <summary>One product at one branch, in the currency of the branch's region.</summary>
public sealed record RepairsRow(
    int BranchId,
    string BranchCode,
    string BranchName,
    int ProductId,
    string Sku,
    string ProductName,
    Currency Currency,
    RepairFigures Figures);

/// <summary>One currency's totals: money is never added across currencies.</summary>
public sealed record RepairsTotals(Currency Currency, RepairFigures Figures);

/// <summary>The repairs report (M20): totals per currency over every row, the page of rows, and how many repairs are still open (counted in none of it).</summary>
public sealed record RepairsReportResponse(
    DateOnly From, DateOnly To, int OpenRepairs, IReadOnlyList<RepairsTotals> Totals, PagedResult<RepairsRow> Rows);

/// <summary>
/// Repairs (M20): for repairs closed in the period (the branch's days), by product at each branch
/// as the unit is now. A repair with no order, no cost or no damage charge recovers nothing.
/// </summary>
internal static class RepairsReport
{
    public static async Task<Results<Ok<RepairsReportResponse>, ProblemHttpResult, ValidationProblem, CsvResult>> GetAsync(
        [Description("First day, yyyy-MM-dd, in the branch's time zone.")] DateOnly? from,
        [Description("Last day, yyyy-MM-dd, included.")] DateOnly? to,
        [Description("Only this branch; otherwise every branch the caller may read.")] int? branchId,
        [Description("Page number, from 1.")] int? page,
        [Description("Rows per page, 1 to 100, default 20.")] int? pageSize,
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

        var lines = await RowsAsync(db, branches, from!.Value, to!.Value, ct);
        if (CsvResult.Wanted(http.Request))
        {
            return new CsvResult(CsvResult.FileName("repairs", from, to), CsvRows(lines));
        }

        var ids = branches.Select(b => b.Id).ToList();
        var open = await db.Repairs().AsNoTracking()
            .Where(r => r.Status == RepairStatus.Open)
            .Join(db.Assets().AsNoTracking(), r => r.AssetId, a => a.Id, (r, a) => a.BranchId)
            .CountAsync(b => ids.Contains(b), ct);
        var totals = lines.GroupBy(l => l.Row.Currency).OrderBy(g => g.Key)
            .Select(g => new RepairsTotals(g.Key, Figures([.. g.SelectMany(l => l.Repairs)])))
            .ToList();
        var (p, size) = Paging.Normalize(page, pageSize);
        return TypedResults.Ok(new RepairsReportResponse(
            from.Value, to.Value, open, totals,
            new PagedResult<RepairsRow>([.. lines.Skip((p - 1) * size).Take(size).Select(l => l.Row)], p, size, lines.Count)));
    }

    private static IEnumerable<IReadOnlyList<CsvCell>> CsvRows(IReadOnlyList<Line> lines)
    {
        yield return ["Branch code", "Branch", "SKU", "Product", "Currency", "Repairs", "Retired", "Days out", "Cost", "Charged", "Not recovered"];
        foreach (var line in lines)
        {
            var r = line.Row;
            yield return
            [
                r.BranchCode, r.BranchName, r.Sku, r.ProductName, r.Currency.ToString(), CsvCell.Number(r.Figures.Repairs),
                CsvCell.Number(r.Figures.Retired), CsvCell.Number(r.Figures.DaysOut), CsvCell.Number(r.Figures.Cost),
                CsvCell.Number(r.Figures.Charged), CsvCell.Number(r.Figures.NotRecovered),
            ];
        }
    }

    /// <summary>One closed repair as the report counts it.</summary>
    internal sealed record Counted(bool Retired, int DaysOut, RepairRecovery Recovery);

    internal sealed record Line(RepairsRow Row, IReadOnlyList<Counted> Repairs);

    private static RepairFigures Figures(IReadOnlyCollection<Counted> repairs) => new(
        repairs.Count,
        repairs.Count(r => r.Retired),
        repairs.Sum(r => r.DaysOut),
        Amounts.Format(repairs.Sum(r => r.Recovery.Cost)),
        Amounts.Format(repairs.Sum(r => r.Recovery.Charged)),
        Amounts.Format(repairs.Sum(r => r.Recovery.NotRecovered)));

    /// <summary>Every row, by branch code and then SKU.</summary>
    internal static async Task<List<Line>> RowsAsync(
        AppDbContext db, IReadOnlyList<ReportBranch> branches, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var lines = new List<Line>();
        foreach (var branch in branches)
        {
            var period = ReportScope.PeriodAt(branch, from, to);
            var closed = await (
                from r in db.Repairs().AsNoTracking()
                join a in db.Assets().AsNoTracking() on r.AssetId equals a.Id
                join p in db.Products().AsNoTracking() on a.ProductId equals p.Id
                where a.BranchId == branch.Id && r.Status == RepairStatus.Closed && r.ClosedAt >= period.Start && r.ClosedAt < period.End
                select new { r.AssetId, r.OrderId, r.Outcome, r.Cost, r.OpenedAt, ClosedAt = r.ClosedAt!.Value, ProductId = p.Id, p.Sku, p.Name })
                .ToListAsync(ct);
            if (closed.Count == 0)
            {
                continue;
            }

            var orderIds = closed.Where(c => c.OrderId != null).Select(c => c.OrderId!.Value).Distinct().ToList();
            var charges = await DamageChargedAsync(db, orderIds, ct);
            foreach (var product in closed.GroupBy(c => c.ProductId).OrderBy(g => g.First().Sku, StringComparer.Ordinal))
            {
                var counted = product.Select(c => new Counted(
                    c.Outcome == RepairOutcome.Retired,
                    Math.Max(0, BranchRules.LocalDate(c.ClosedAt, branch.TimeZoneId).DayNumber - BranchRules.LocalDate(c.OpenedAt, branch.TimeZoneId).DayNumber),
                    RepairRecoveryCalculator.Of(c.Cost, c.OrderId is { } order ? charges[(order, c.AssetId)] : []))).ToList();
                var first = product.First();
                lines.Add(new Line(
                    new RepairsRow(branch.Id, branch.Code, branch.Name, first.ProductId, first.Sku, first.Name, branch.Currency, Figures(counted)),
                    counted));
            }
        }

        return lines;
    }

    /// <summary>The damage charged on each unit of these orders, less what credit notes took back of each charge (M21).</summary>
    private static async Task<ILookup<(int OrderId, int AssetId), decimal>> DamageChargedAsync(
        AppDbContext db, List<int> orderIds, CancellationToken ct)
    {
        // An invoice copies its order's charges in the order of their ids, and a closed order's
        // charges cannot change, so a charge's place is its line on the invoice.
        var all = await db.OrderCharges().AsNoTracking()
            .Where(c => orderIds.Contains(c.OrderId))
            .OrderBy(c => c.Id)
            .Select(c => new { c.OrderId, c.Type, c.AssetId, c.Net })
            .ToListAsync(ct);
        var credited = (await db.CreditNotes().AsNoTracking()
                .Where(n => orderIds.Contains(n.OrderId) && !db.DebitNotes().Any(d => d.ReversesCreditNoteId == n.Id))
                .Select(n => new { n.OrderId, n.Lines })
                .ToListAsync(ct))
            .SelectMany(n => OrderJson.Read<List<CreditNoteLine>>(n.Lines)
                .Where(l => l.Kind == CreditLineKind.Charge)
                .Select(l => (n.OrderId, l.Index, Net: decimal.Parse(l.Net.Amount, System.Globalization.CultureInfo.InvariantCulture))))
            .GroupBy(l => (l.OrderId, l.Index))
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Net));

        // Debit notes add charges after the order's own (M22).
        var added = (await db.DebitNotes().AsNoTracking()
                .Where(n => orderIds.Contains(n.OrderId) && n.ReversesCreditNoteId == null)
                .OrderBy(n => n.Id)
                .Select(n => new { n.OrderId, n.Lines })
                .ToListAsync(ct))
            .SelectMany(n => OrderJson.Read<List<DebitNoteLine>>(n.Lines)
                .Select(l => new { n.OrderId, Type = l.Type!.Value, l.AssetId, Net = decimal.Parse(l.Net.Amount, System.Globalization.CultureInfo.InvariantCulture) }));
        return all.Concat(added).GroupBy(c => c.OrderId)
            .SelectMany(order => order.Select((c, index) => (Charge: c, Net: c.Net - credited.GetValueOrDefault((c.OrderId, index)))))
            .Where(x => x.Charge.Type == ChargeType.Damage && x.Charge.AssetId != null)
            .ToLookup(x => (x.Charge.OrderId, x.Charge.AssetId!.Value), x => x.Net);
    }
}

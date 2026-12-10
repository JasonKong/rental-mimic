using System.ComponentModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Reports;

/// <summary>One product at one branch: its units, the unit-days they were available and hired, and the ratio.</summary>
public sealed record UtilisationRow(
    int BranchId,
    string BranchCode,
    string BranchName,
    int ProductId,
    string Sku,
    string ProductName,
    int Units,
    decimal AvailableUnitDays,
    decimal HiredUnitDays,
    decimal? Utilisation);

/// <summary>The whole of the report, over every row and not only the page.</summary>
public sealed record UtilisationTotals(int Units, decimal AvailableUnitDays, decimal HiredUnitDays, decimal? Utilisation);

/// <summary>The utilisation report (M17): the page of rows, and the totals over all of them.</summary>
public sealed record UtilisationReportResponse(DateOnly From, DateOnly To, UtilisationTotals Totals, PagedResult<UtilisationRow> Rows);

/// <summary>
/// Utilisation (M17): for each product at each branch, how many unit-days its units were
/// available (in service, from the day they were acquired, outside maintenance blocks) and how
/// many were hired (order bookings, to the actual return), over whole local days of the branch.
/// </summary>
internal static class UtilisationReport
{
    public static async Task<Results<Ok<UtilisationReportResponse>, ProblemHttpResult, ValidationProblem, CsvResult>> GetAsync(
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

        var rows = await RowsAsync(db, branches, from!.Value, to!.Value, ct);
        if (CsvResult.Wanted(http.Request))
        {
            return new CsvResult(CsvResult.FileName("utilisation", from, to), CsvRows(rows));
        }

        var available = TimeSpan.FromTicks(rows.Sum(r => r.AvailableTicks));
        var hired = TimeSpan.FromTicks(rows.Sum(r => r.HiredTicks));
        var (p, size) = Paging.Normalize(page, pageSize);
        return TypedResults.Ok(new UtilisationReportResponse(
            from.Value,
            to.Value,
            new UtilisationTotals(rows.Sum(r => r.Row.Units), UtilisationCalculator.Days(available), UtilisationCalculator.Days(hired), UtilisationCalculator.Ratio(available, hired)),
            new PagedResult<UtilisationRow>([.. rows.Skip((p - 1) * size).Take(size).Select(r => r.Row)], p, size, rows.Count)));
    }

    private static IEnumerable<IReadOnlyList<CsvCell>> CsvRows(IReadOnlyList<Line> rows)
    {
        yield return ["Branch code", "Branch", "SKU", "Product", "Units", "Available unit-days", "Hired unit-days", "Utilisation"];
        foreach (var line in rows)
        {
            var r = line.Row;
            yield return
            [
                r.BranchCode, r.BranchName, r.Sku, r.ProductName, CsvCell.Number(r.Units),
                CsvCell.Number(Fmt(r.AvailableUnitDays)), CsvCell.Number(Fmt(r.HiredUnitDays)),
                r.Utilisation is { } u ? CsvCell.Number(Fmt(u, "0.0000")) : string.Empty,
            ];
        }
    }

    private static string Fmt(decimal value, string format = "0.00") => value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);

    internal sealed record Line(UtilisationRow Row, long AvailableTicks, long HiredTicks);

    /// <summary>Every row, by branch code and then SKU. Products with no unit at the branch have no row.</summary>
    internal static async Task<List<Line>> RowsAsync(
        AppDbContext db, IReadOnlyList<ReportBranch> branches, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var lines = new List<Line>();
        foreach (var branch in branches)
        {
            var period = ReportScope.PeriodAt(branch, from, to);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(branch.TimeZoneId);
            var assets = await db.Assets().AsNoTracking()
                .Where(a => a.BranchId == branch.Id)
                .Select(a => new { a.Id, a.ProductId, a.Status, a.AcquiredOn })
                .ToListAsync(ct);
            if (assets.Count == 0)
            {
                continue;
            }

            var ids = assets.Select(a => a.Id).ToList();
            var changes = (await db.AssetStatusChanges().AsNoTracking()
                .Where(c => ids.Contains(c.AssetId))
                .Select(c => new { c.AssetId, c.FromStatus, c.ToStatus, c.At })
                .ToListAsync(ct))
                .ToLookup(c => c.AssetId);
            var bookings = (await db.Bookings().AsNoTracking()
                .Where(b => ids.Contains(b.AssetId)
                    && b.Status == BookingStatus.Active
                    && (b.Kind == BookingKind.Order || b.Kind == BookingKind.Maintenance)
                    && b.StartAt < period.End
                    && b.EndAt > period.Start)
                .Select(b => new { b.AssetId, b.Kind, b.StartAt, b.EndAt })
                .ToListAsync(ct))
                .ToLookup(b => b.AssetId);

            var units = assets.Select(asset =>
            {
                var acquired = new DateTimeOffset(asset.AcquiredOn.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(asset.AcquiredOn.ToDateTime(TimeOnly.MinValue)));
                var inService = InServiceSpans(asset.Status, [.. changes[asset.Id].OrderBy(c => c.At).Select(c => (c.FromStatus, c.ToStatus, c.At))], acquired, period);
                var blocks = bookings[asset.Id].Where(b => b.Kind == BookingKind.Maintenance).Select(b => new Span(b.StartAt, b.EndAt));
                var available = UtilisationCalculator.Subtract(inService, UtilisationCalculator.Union(blocks));
                var hired = bookings[asset.Id].Where(b => b.Kind == BookingKind.Order).Select(b => new Span(b.StartAt, b.EndAt)).ToList();
                return new UnitTime(asset.ProductId, available, hired);
            }).ToList();

            var products = await db.Products().AsNoTracking()
                .Where(p => units.Select(u => u.ProductId).Contains(p.Id))
                .Select(p => new { p.Id, p.Sku, p.Name })
                .ToDictionaryAsync(p => p.Id, ct);
            foreach (var product in UtilisationCalculator.Calculate(period, units).OrderBy(t => products[t.ProductId].Sku, StringComparer.Ordinal))
            {
                var info = products[product.ProductId];
                lines.Add(new Line(
                    new UtilisationRow(
                        branch.Id, branch.Code, branch.Name, product.ProductId, info.Sku, info.Name, product.Units,
                        UtilisationCalculator.Days(product.Available), UtilisationCalculator.Days(product.Hired),
                        UtilisationCalculator.Ratio(product.Available, product.Hired)),
                    product.Available.Ticks,
                    product.Hired.Ticks));
            }
        }

        return lines;
    }

    /// <summary>
    /// The spans of the period in which an asset was in service, from the day it was acquired: its
    /// status before its first change is that change's <c>FromStatus</c>, or its current one when
    /// it has never changed.
    /// </summary>
    internal static List<Span> InServiceSpans(
        AssetStatus current, IReadOnlyList<(AssetStatus From, AssetStatus To, DateTimeOffset At)> changes, DateTimeOffset acquired, Span period)
    {
        var status = changes.Count > 0 ? changes[0].From : current;
        var spans = new List<Span>();
        var since = period.Start;
        foreach (var (_, to, at) in changes)
        {
            if (at > since)
            {
                if (status == AssetStatus.InService)
                {
                    spans.Add(new Span(since, at));
                }

                since = at;
            }

            status = to;
        }

        if (status == AssetStatus.InService)
        {
            spans.Add(new Span(since, period.End));
        }

        return UtilisationCalculator.Union(UtilisationCalculator.Clip(spans, new Span(acquired > period.Start ? acquired : period.Start, period.End)));
    }
}

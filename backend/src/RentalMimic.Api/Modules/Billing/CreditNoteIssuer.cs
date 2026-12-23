using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>
/// Makes a credit note for an invoice (M21), numbered from the region's counter. It is not added
/// to the context: the caller saves it, in the transaction that took the number.
/// </summary>
internal sealed class CreditNoteIssuer(AppDbContext db)
{
    public async Task<(CreditNote? Note, IReadOnlyList<CreditProblem> Problems)> IssueAsync(
        Invoice invoice,
        int regionId,
        IReadOnlyList<CreditRequest> requests,
        string reason,
        int by,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var (input, lines) = await CreditNoteViews.InputAsync(db, invoice, ct);
        var (figures, problems) = CreditNoteCalculator.Calculate(input, requests);
        if (figures is null)
        {
            return (null, problems);
        }

        var region = await db.Set<Region>().AsNoTracking().Where(r => r.Id == regionId).Select(r => r.Code).SingleAsync(ct);
        var copied = requests
            .Select(r => new CreditNoteLine(
                r.Kind, r.Index, lines.Single(l => l.Kind == r.Kind && l.Index == r.Index).Description, Money.Of(r.Amount, invoice.Currency)))
            .ToList();
        return (
            new CreditNote
            {
                InvoiceId = invoice.Id,
                OrderId = invoice.OrderId,
                Number = CreditNoteNumber.For(region, await NextNumberAsync(regionId, ct)),
                IssuedAt = now,
                IssuedBy = by,
                Reason = reason,
                Lines = OrderJson.Write(copied),
                HireNet = figures.HireNet,
                HireTax = figures.HireTax,
                ChargesNet = figures.ChargesNet,
                ChargesTax = figures.ChargesTax,
                Total = figures.Total,
            },
            problems);
    }

    /// <summary>The region's next number, held until the transaction ends, as <see cref="InvoiceIssuer"/> takes an invoice's.</summary>
    private async Task<int> NextNumberAsync(int regionId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            MERGE [CreditNoteCounters] WITH (HOLDLOCK) AS counter
            USING (SELECT {regionId} AS [RegionId]) AS wanted ON counter.[RegionId] = wanted.[RegionId]
            WHEN MATCHED THEN UPDATE SET counter.[Last] = counter.[Last] + 1
            WHEN NOT MATCHED THEN INSERT ([RegionId], [Last]) VALUES (wanted.[RegionId], 1)
            OUTPUT inserted.[Last] AS [Value];
            """).ToListAsync(ct)).Single();
}

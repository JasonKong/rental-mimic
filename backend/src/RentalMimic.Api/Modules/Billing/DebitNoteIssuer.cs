using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>
/// Makes a debit note for an invoice (M22), numbered from the region's counter, as
/// <see cref="CreditNoteIssuer"/> makes a credit note. The caller saves it.
/// </summary>
internal sealed class DebitNoteIssuer(AppDbContext db)
{
    public async Task<DebitNote> IssueAsync(
        Invoice invoice, int regionId, DebitNoteRequest request, int by, DateTimeOffset now, CancellationToken ct)
    {
        var assets = request.Lines.Where(l => l.AssetId != null).Select(l => l.AssetId!.Value).ToList();
        var tags = await db.Assets().AsNoTracking().Where(a => assets.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.AssetTag, ct);
        var lines = request.Lines
            .Select(l => new DebitNoteLine(
                l.Type, l.Description.Trim(), l.AssetId, l.AssetId is { } a ? tags[a] : null, Money.Of(l.Amount, invoice.Currency)))
            .ToList();
        var net = request.Lines.Sum(l => l.Amount);
        var tax = request.Lines.Sum(l => SettlementCalculator.TaxOf(l.Amount, invoice.TaxRate));
        return new DebitNote
        {
            InvoiceId = invoice.Id,
            OrderId = invoice.OrderId,
            Number = await NumberAsync(regionId, ct),
            IssuedAt = now,
            IssuedBy = by,
            Reason = request.Reason.Trim(),
            Lines = OrderJson.Write(lines),
            ChargesNet = net,
            ChargesTax = tax,
            Total = net + tax,
        };
    }

    /// <summary>A debit note that repeats a credit note's amounts and tax exactly, and so takes it back.</summary>
    public async Task<DebitNote> ReverseAsync(
        Invoice invoice, CreditNote credit, int regionId, string reason, int by, DateTimeOffset now, CancellationToken ct)
    {
        var lines = OrderJson.Read<List<CreditNoteLine>>(credit.Lines)
            .Select(l => new DebitNoteLine(null, l.Description, null, null, l.Net))
            .ToList();
        return new DebitNote
        {
            InvoiceId = invoice.Id,
            OrderId = invoice.OrderId,
            Number = await NumberAsync(regionId, ct),
            IssuedAt = now,
            IssuedBy = by,
            Reason = reason,
            ReversesCreditNoteId = credit.Id,
            Lines = OrderJson.Write(lines),
            HireNet = credit.HireNet,
            HireTax = credit.HireTax,
            ChargesNet = credit.ChargesNet,
            ChargesTax = credit.ChargesTax,
            Total = credit.Total,
        };
    }

    /// <summary>The region's next number, held until the transaction ends.</summary>
    private async Task<string> NumberAsync(int regionId, CancellationToken ct)
    {
        var region = await db.Set<Region>().AsNoTracking().Where(r => r.Id == regionId).Select(r => r.Code).SingleAsync(ct);
        var next = (await db.Database.SqlQuery<int>($"""
            MERGE [DebitNoteCounters] WITH (HOLDLOCK) AS counter
            USING (SELECT {regionId} AS [RegionId]) AS wanted ON counter.[RegionId] = wanted.[RegionId]
            WHEN MATCHED THEN UPDATE SET counter.[Last] = counter.[Last] + 1
            WHEN NOT MATCHED THEN INSERT ([RegionId], [Last]) VALUES (wanted.[RegionId], 1)
            OUTPUT inserted.[Last] AS [Value];
            """).ToListAsync(ct)).Single();
        return DebitNoteNumber.For(region, next);
    }
}

/// <summary>Debit note numbers: the region's code, <c>DN</c> and six digits.</summary>
public static class DebitNoteNumber
{
    public static string For(string regionCode, int sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(regionCode);
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{regionCode}-DN-{sequence:D6}");
    }
}

using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>
/// Makes an order's invoice (M16): a copy of what the order, its customer and its branch say now,
/// numbered from the region's counter. It is added to the context, not saved: the close, or the
/// seed, saves it with the rest.
/// </summary>
internal sealed class InvoiceIssuer(AppDbContext db)
{
    public async Task<Invoice> IssueAsync(
        Order order, OrderBranchInfo branch, SettlementFigures figures, decimal writtenOff, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        var region = await db.Set<Region>().AsNoTracking().Where(r => r.Id == branch.RegionId).Select(r => r.Code).SingleAsync(ct);
        var customer = await db.Set<Customer>().AsNoTracking().Where(c => c.Id == order.CustomerId)
            .Select(c => new { c.Code, c.Name }).SingleAsync(ct);
        var number = InvoiceNumber.For(region, await NextNumberAsync(branch.RegionId, ct));
        var response = await OrderViews.ToResponseAsync(db, order, branch, now, ct);
        var skus = response.Lines.Select(l => l.Sku).ToList();
        var categories = await (
            from p in db.Products().AsNoTracking()
            join c in db.Set<Category>().AsNoTracking() on p.CategoryId equals c.Id
            where skus.Contains(p.Sku)
            select new { p.Sku, c.Name }).ToDictionaryAsync(x => x.Sku, x => x.Name, ct);
        var lines = response.Lines.Select(l => new InvoiceLine(
            l.Sku, l.ProductName, l.Quantity, l.IsHalfDay, l.ChargeableDays, l.Units, l.RentalCharge, l.Gross, l.Discount, l.Net,
            [.. l.Assets.Select(a => a.AssetTag)], categories.GetValueOrDefault(l.Sku))).ToList();
        var charges = figures.Charges.Select(c => new InvoiceCharge(
            c.Charge.Type,
            c.Charge.Description,
            c.Tag,
            Money.Of(c.Charge.Net, order.Currency),
            Money.Of(c.Charge.Tax, order.Currency),
            Money.Of(c.Charge.Total, order.Currency))).ToList();
        var chargesTotal = figures.Charges.Sum(c => c.Charge.Total);
        return new Invoice
        {
            OrderId = order.Id,
            Number = number,
            IssuedAt = now,
            Currency = order.Currency,
            TaxRate = order.TaxRate,
            OrderNumber = order.Number,
            CustomerCode = customer.Code,
            CustomerName = customer.Name,
            BranchCode = branch.Code,
            BranchName = branch.Name,
            Lines = OrderJson.Write(lines),
            ChargeLines = OrderJson.Write(charges),
            Gross = order.Gross,
            Discount = order.Discount,
            Subtotal = order.Subtotal,
            HireTax = order.Tax,
            ChargesNet = figures.Charges.Sum(c => c.Charge.Net),
            ChargesTax = figures.Charges.Sum(c => c.Charge.Tax),
            Total = order.Total + chargesTotal,
            DepositApplied = figures.Deposit is { Status: PaymentStatus.Paid } deposit ? deposit.Amount : 0m,
            PaidAtBranch = figures.Taken,
            RefundedAtBranch = figures.GivenBack,
            WrittenOff = writtenOff,
            WriteOffReason = writtenOff > 0m ? reason : null,
        };
    }

    /// <summary>
    /// The region's next invoice number. The statement holds the region's counter row until the
    /// transaction ends, so two closes in one region queue and a close that fails uses no number.
    /// The query is not composed: SQL Server refuses <c>MERGE</c> inside a subquery.
    /// </summary>
    private async Task<int> NextNumberAsync(int regionId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            MERGE [InvoiceCounters] WITH (HOLDLOCK) AS counter
            USING (SELECT {regionId} AS [RegionId]) AS wanted ON counter.[RegionId] = wanted.[RegionId]
            WHEN MATCHED THEN UPDATE SET counter.[Last] = counter.[Last] + 1
            WHEN NOT MATCHED THEN INSERT ([RegionId], [Last]) VALUES (wanted.[RegionId], 1)
            OUTPUT inserted.[Last] AS [Value];
            """).ToListAsync(ct)).Single();
}

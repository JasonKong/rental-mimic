using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>What a charge is for.</summary>
public enum ChargeType
{
    Damage,
    Cleaning,
    Other,
}

/// <summary>
/// Something the customer owes beyond the hire (M16): a damaged unit, cleaning. Added to a returned
/// order. <see cref="TaxRate"/> is the order's rate when the charge was added.
/// </summary>
public sealed class OrderCharge : AuditableEntity
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public ChargeType Type { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>A unit of the order that came back damaged, for a damage charge.</summary>
    public int? AssetId { get; set; }

    public decimal Net { get; set; }

    public decimal TaxRate { get; set; }

    public decimal Tax { get; set; }

    public decimal Total { get; set; }
}

/// <summary>Money taken from the customer at the branch, or given back.</summary>
public enum PaymentKind
{
    Payment,
    Refund,
}

/// <summary>How money was taken or given back at the branch. Only a record: nothing moves in this app.</summary>
public enum PaymentMethod
{
    Cash,
    Card,
    BankTransfer,

    /// <summary>Back to the card the deposit was paid with (M22): only the card return makes it.</summary>
    Online,
}

/// <summary>
/// A payment taken at the branch, or a refund given there (M16). Insert only: a trigger refuses
/// every update and delete, and <see cref="AuditInterceptor"/> refuses to save one. A mistake is
/// put right with a refund.
/// </summary>
public sealed class OrderPayment : IInsertOnly
{
    public int Id { get; init; }

    public int OrderId { get; init; }

    public PaymentKind Kind { get; init; }

    public PaymentMethod Method { get; init; }

    public decimal Amount { get; init; }

    /// <summary>A receipt or transfer number, if staff keep one.</summary>
    public string? Reference { get; init; }

    public DateTimeOffset At { get; init; }

    public int TakenBy { get; init; }
}

/// <summary>
/// The invoice of a closed order (M16). It copies what it needs, so a later change to a price
/// list, a customer or a product changes no invoice. Insert only. <c>Total</c> is the hire's total
/// and the charges' totals; <c>Total − DepositApplied − PaidAtBranch + RefundedAtBranch −
/// WrittenOff</c> is always zero.
/// </summary>
public sealed class Invoice : IInsertOnly
{
    public int Id { get; init; }

    public int OrderId { get; init; }

    /// <summary><c>&lt;RegionCode&gt;-INV-&lt;000000&gt;</c>, with no gaps within a region.</summary>
    public string Number { get; init; } = string.Empty;

    public DateTimeOffset IssuedAt { get; init; }

    public Currency Currency { get; init; }

    public decimal TaxRate { get; init; }

    public string OrderNumber { get; init; } = string.Empty;

    public string CustomerCode { get; init; } = string.Empty;

    public string CustomerName { get; init; } = string.Empty;

    public string BranchCode { get; init; } = string.Empty;

    public string BranchName { get; init; } = string.Empty;

    /// <summary>JSON: the hire's lines at their rates.</summary>
    public string Lines { get; init; } = "[]";

    /// <summary>JSON: the charges.</summary>
    public string ChargeLines { get; init; } = "[]";

    public decimal Gross { get; init; }

    public decimal Discount { get; init; }

    public decimal Subtotal { get; init; }

    public decimal HireTax { get; init; }

    public decimal ChargesNet { get; init; }

    public decimal ChargesTax { get; init; }

    public decimal Total { get; init; }

    public decimal DepositApplied { get; init; }

    public decimal PaidAtBranch { get; init; }

    public decimal RefundedAtBranch { get; init; }

    public decimal WrittenOff { get; init; }

    public string? WriteOffReason { get; init; }
}

/// <summary>The last invoice number a region has used (M16). A close takes the region's row, so numbers have no gaps.</summary>
public sealed class InvoiceCounter
{
    public int RegionId { get; set; }

    public int Last { get; set; }
}

/// <summary>
/// A credit note (M21): all or part of what one invoice billed, taken back without changing it.
/// Insert only. <c>Total</c> is the four figures added up.
/// </summary>
public sealed class CreditNote : IInsertOnly
{
    public int Id { get; init; }

    public int InvoiceId { get; init; }

    public int OrderId { get; init; }

    /// <summary><c>&lt;RegionCode&gt;-CN-&lt;000000&gt;</c>, with no gaps within a region.</summary>
    public string Number { get; init; } = string.Empty;

    public DateTimeOffset IssuedAt { get; init; }

    public int IssuedBy { get; init; }

    public string Reason { get; init; } = string.Empty;

    /// <summary>JSON: the lines credited.</summary>
    public string Lines { get; init; } = "[]";

    public decimal HireNet { get; init; }

    public decimal HireTax { get; init; }

    public decimal ChargesNet { get; init; }

    public decimal ChargesTax { get; init; }

    public decimal Total { get; init; }
}

/// <summary>The last credit note number a region has used (M21), taken as an invoice number is.</summary>
public sealed class CreditNoteCounter
{
    public int RegionId { get; set; }

    public int Last { get; set; }
}

/// <summary>
/// A debit note (M22): charges added to an invoice that billed too little, or a credit note taken
/// back. Insert only. <c>Total</c> is the four figures added up.
/// </summary>
public sealed class DebitNote : IInsertOnly
{
    public int Id { get; init; }

    public int InvoiceId { get; init; }

    public int OrderId { get; init; }

    /// <summary><c>&lt;RegionCode&gt;-DN-&lt;000000&gt;</c>, with no gaps within a region.</summary>
    public string Number { get; init; } = string.Empty;

    public DateTimeOffset IssuedAt { get; init; }

    public int IssuedBy { get; init; }

    public string Reason { get; init; } = string.Empty;

    /// <summary>The credit note this takes back; null for more charges.</summary>
    public int? ReversesCreditNoteId { get; init; }

    /// <summary>JSON: the lines charged.</summary>
    public string Lines { get; init; } = "[]";

    public decimal HireNet { get; init; }

    public decimal HireTax { get; init; }

    public decimal ChargesNet { get; init; }

    public decimal ChargesTax { get; init; }

    public decimal Total { get; init; }
}

/// <summary>The last debit note number a region has used (M22).</summary>
public sealed class DebitNoteCounter
{
    public int RegionId { get; set; }

    public int Last { get; set; }
}

public static class BillingDb
{
    public const string DebitNotesTrigger = "DebitNotes_InsertOnly";

    public static DbSet<DebitNote> DebitNotes(this AppDbContext db) => db.Set<DebitNote>();
    public const string CreditNotesTrigger = "CreditNotes_InsertOnly";

    public static DbSet<CreditNote> CreditNotes(this AppDbContext db) => db.Set<CreditNote>();
    public const string InvoicesTrigger = "Invoices_InsertOnly";

    public static DbSet<Invoice> Invoices(this AppDbContext db) => db.Set<Invoice>();

    public const string PaymentsTrigger = "OrderPayments_InsertOnly";

    public static DbSet<OrderCharge> OrderCharges(this AppDbContext db) => db.Set<OrderCharge>();

    public static DbSet<OrderPayment> OrderPayments(this AppDbContext db) => db.Set<OrderPayment>();
}

internal sealed class OrderChargeConfiguration : IEntityTypeConfiguration<OrderCharge>
{
    public const int MaxDescriptionLength = 200;

    public void Configure(EntityTypeBuilder<OrderCharge> charge)
    {
        charge.ToTable("OrderCharges", table =>
        {
            table.HasCheckConstraint("CK_OrderCharges_Type", $"[Type] IN ({string.Join(", ", Enum.GetValues<ChargeType>().Select(v => $"'{v}'"))})");
            table.HasCheckConstraint(
                "CK_OrderCharges_Amounts",
                $"[Net] > 0 AND [Net] <= {SettlementCalculator.MaxCharge:0} AND [TaxRate] >= 0 AND [Tax] >= 0 AND [Total] = [Net] + [Tax]");
        });
        charge.HasIndex(c => c.OrderId);
        charge.Property(c => c.Type).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        charge.Property(c => c.Description).HasMaxLength(MaxDescriptionLength);
        charge.Property(c => c.Net).HasPrecision(19, 2);
        charge.Property(c => c.TaxRate).HasPrecision(5, 4);
        charge.Property(c => c.Tax).HasPrecision(19, 2);
        charge.Property(c => c.Total).HasPrecision(19, 2);
        charge.HasOne<Order>().WithMany().HasForeignKey(c => c.OrderId).OnDelete(DeleteBehavior.Restrict);
        charge.HasOne<Asset>().WithMany().HasForeignKey(c => c.AssetId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderPaymentConfiguration : IEntityTypeConfiguration<OrderPayment>
{
    public const int MaxReferenceLength = 100;

    public void Configure(EntityTypeBuilder<OrderPayment> payment)
    {
        // The trigger tells EF not to read the new id back with OUTPUT, which SQL Server refuses
        // on a table with triggers.
        payment.ToTable("OrderPayments", table =>
        {
            table.HasTrigger(BillingDb.PaymentsTrigger);
            table.HasCheckConstraint("CK_OrderPayments_Kind", $"[Kind] IN ({All<PaymentKind>()})");
            table.HasCheckConstraint("CK_OrderPayments_Method", $"[Method] IN ({All<PaymentMethod>()})");
            table.HasCheckConstraint("CK_OrderPayments_Amount", "[Amount] > 0");
        });
        payment.HasIndex(p => p.OrderId);
        payment.Property(p => p.Kind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        payment.Property(p => p.Method).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        payment.Property(p => p.Amount).HasPrecision(19, 2);
        payment.Property(p => p.Reference).HasMaxLength(MaxReferenceLength);
        payment.HasOne<Order>().WithMany().HasForeignKey(p => p.OrderId).OnDelete(DeleteBehavior.Restrict);
        payment.HasOne<AppUser>().WithMany().HasForeignKey(p => p.TakenBy).OnDelete(DeleteBehavior.Restrict);
    }

    private static string All<TEnum>()
        where TEnum : struct, Enum =>
        string.Join(", ", Enum.GetValues<TEnum>().Select(v => $"'{v}'"));
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public const int MaxWriteOffReasonLength = 200;

    public void Configure(EntityTypeBuilder<Invoice> invoice)
    {
        // The trigger tells EF not to read the new id back with OUTPUT, which SQL Server refuses
        // on a table with triggers.
        invoice.ToTable("Invoices", table =>
        {
            table.HasTrigger(BillingDb.InvoicesTrigger);
            table.HasCheckConstraint("CK_Invoices_Json", "ISJSON([Lines]) = 1 AND ISJSON([ChargeLines]) = 1");
            table.HasCheckConstraint(
                "CK_Invoices_Amounts",
                "[Gross] >= 0 AND [Discount] >= 0 AND [Discount] <= [Gross] AND [Subtotal] = [Gross] - [Discount] AND [HireTax] >= 0"
                + " AND [ChargesNet] >= 0 AND [ChargesTax] >= 0 AND [Total] = [Subtotal] + [HireTax] + [ChargesNet] + [ChargesTax]");
            table.HasCheckConstraint(
                "CK_Invoices_Settled",
                "[DepositApplied] >= 0 AND [PaidAtBranch] >= 0 AND [RefundedAtBranch] >= 0 AND [WrittenOff] >= 0"
                + " AND [Total] - [DepositApplied] - [PaidAtBranch] + [RefundedAtBranch] - [WrittenOff] = 0"
                + " AND (([WrittenOff] > 0 AND [WriteOffReason] IS NOT NULL) OR ([WrittenOff] = 0 AND [WriteOffReason] IS NULL))");
        });
        invoice.HasIndex(i => i.OrderId).IsUnique();
        invoice.HasIndex(i => i.Number).IsUnique();
        invoice.Property(i => i.Number).HasMaxLength(30).IsUnicode(false);
        invoice.Property(i => i.Currency).HasConversion<string>().HasMaxLength(3).IsUnicode(false);
        invoice.Property(i => i.TaxRate).HasPrecision(5, 4);
        invoice.Property(i => i.OrderNumber).HasMaxLength(20).IsUnicode(false);
        invoice.Property(i => i.CustomerCode).HasMaxLength(30);
        invoice.Property(i => i.CustomerName).HasMaxLength(200);
        invoice.Property(i => i.BranchCode).HasMaxLength(20);
        invoice.Property(i => i.BranchName).HasMaxLength(200);
        invoice.Property(i => i.Lines).HasColumnType("nvarchar(max)");
        invoice.Property(i => i.ChargeLines).HasColumnType("nvarchar(max)");
        invoice.Property(i => i.WriteOffReason).HasMaxLength(MaxWriteOffReasonLength);
        foreach (var amount in new[] { nameof(Invoice.Gross), nameof(Invoice.Discount), nameof(Invoice.Subtotal), nameof(Invoice.HireTax),
            nameof(Invoice.ChargesNet), nameof(Invoice.ChargesTax), nameof(Invoice.Total), nameof(Invoice.DepositApplied),
            nameof(Invoice.PaidAtBranch), nameof(Invoice.RefundedAtBranch), nameof(Invoice.WrittenOff) })
        {
            invoice.Property(amount).HasPrecision(19, 2);
        }

        invoice.HasOne<Order>().WithMany().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CreditNoteConfiguration : IEntityTypeConfiguration<CreditNote>
{
    public const int MaxReasonLength = 200;

    public void Configure(EntityTypeBuilder<CreditNote> note)
    {
        note.ToTable("CreditNotes", table =>
        {
            table.HasTrigger(BillingDb.CreditNotesTrigger);
            table.HasCheckConstraint("CK_CreditNotes_Json", "ISJSON([Lines]) = 1");
            table.HasCheckConstraint(
                "CK_CreditNotes_Amounts",
                "[HireNet] >= 0 AND [HireTax] >= 0 AND [ChargesNet] >= 0 AND [ChargesTax] >= 0 AND [Total] > 0"
                + " AND [Total] = [HireNet] + [HireTax] + [ChargesNet] + [ChargesTax]");
        });
        note.HasIndex(n => n.InvoiceId);
        note.HasIndex(n => n.OrderId);
        note.HasIndex(n => n.Number).IsUnique();
        note.Property(n => n.Number).HasMaxLength(30).IsUnicode(false);
        note.Property(n => n.Reason).HasMaxLength(MaxReasonLength);
        note.Property(n => n.Lines).HasColumnType("nvarchar(max)");
        foreach (var amount in new[] { nameof(CreditNote.HireNet), nameof(CreditNote.HireTax), nameof(CreditNote.ChargesNet),
            nameof(CreditNote.ChargesTax), nameof(CreditNote.Total) })
        {
            note.Property(amount).HasPrecision(19, 2);
        }

        note.HasOne<Invoice>().WithMany().HasForeignKey(n => n.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        note.HasOne<Order>().WithMany().HasForeignKey(n => n.OrderId).OnDelete(DeleteBehavior.Restrict);
        note.HasOne<AppUser>().WithMany().HasForeignKey(n => n.IssuedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DebitNoteConfiguration : IEntityTypeConfiguration<DebitNote>
{
    public void Configure(EntityTypeBuilder<DebitNote> note)
    {
        note.ToTable("DebitNotes", table =>
        {
            table.HasTrigger(BillingDb.DebitNotesTrigger);
            table.HasCheckConstraint("CK_DebitNotes_Json", "ISJSON([Lines]) = 1");
            table.HasCheckConstraint(
                "CK_DebitNotes_Amounts",
                "[HireNet] >= 0 AND [HireTax] >= 0 AND [ChargesNet] >= 0 AND [ChargesTax] >= 0 AND [Total] > 0"
                + " AND [Total] = [HireNet] + [HireTax] + [ChargesNet] + [ChargesTax]");
        });
        note.HasIndex(n => n.InvoiceId);
        note.HasIndex(n => n.OrderId);
        note.HasIndex(n => n.Number).IsUnique();
        // A credit note is taken back at most once.
        note.HasIndex(n => n.ReversesCreditNoteId).IsUnique();
        note.Property(n => n.Number).HasMaxLength(30).IsUnicode(false);
        note.Property(n => n.Reason).HasMaxLength(CreditNoteConfiguration.MaxReasonLength);
        note.Property(n => n.Lines).HasColumnType("nvarchar(max)");
        foreach (var amount in new[] { nameof(DebitNote.HireNet), nameof(DebitNote.HireTax), nameof(DebitNote.ChargesNet),
            nameof(DebitNote.ChargesTax), nameof(DebitNote.Total) })
        {
            note.Property(amount).HasPrecision(19, 2);
        }

        note.HasOne<Invoice>().WithMany().HasForeignKey(n => n.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        note.HasOne<Order>().WithMany().HasForeignKey(n => n.OrderId).OnDelete(DeleteBehavior.Restrict);
        note.HasOne<CreditNote>().WithMany().HasForeignKey(n => n.ReversesCreditNoteId).OnDelete(DeleteBehavior.Restrict);
        note.HasOne<AppUser>().WithMany().HasForeignKey(n => n.IssuedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DebitNoteCounterConfiguration : IEntityTypeConfiguration<DebitNoteCounter>
{
    public void Configure(EntityTypeBuilder<DebitNoteCounter> counter)
    {
        counter.ToTable("DebitNoteCounters", table => table.HasCheckConstraint("CK_DebitNoteCounters_Last", "[Last] >= 1"));
        counter.HasKey(c => c.RegionId);
        counter.Property(c => c.RegionId).ValueGeneratedNever();
        counter.HasOne<Region>().WithMany().HasForeignKey(c => c.RegionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CreditNoteCounterConfiguration : IEntityTypeConfiguration<CreditNoteCounter>
{
    public void Configure(EntityTypeBuilder<CreditNoteCounter> counter)
    {
        counter.ToTable("CreditNoteCounters", table => table.HasCheckConstraint("CK_CreditNoteCounters_Last", "[Last] >= 1"));
        counter.HasKey(c => c.RegionId);
        counter.Property(c => c.RegionId).ValueGeneratedNever();
        counter.HasOne<Region>().WithMany().HasForeignKey(c => c.RegionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InvoiceCounterConfiguration : IEntityTypeConfiguration<InvoiceCounter>
{
    public void Configure(EntityTypeBuilder<InvoiceCounter> counter)
    {
        counter.ToTable("InvoiceCounters", table => table.HasCheckConstraint("CK_InvoiceCounters_Last", "[Last] >= 1"));
        counter.HasKey(c => c.RegionId);
        counter.Property(c => c.RegionId).ValueGeneratedNever();
        counter.HasOne<Region>().WithMany().HasForeignKey(c => c.RegionId).OnDelete(DeleteBehavior.Restrict);
    }
}

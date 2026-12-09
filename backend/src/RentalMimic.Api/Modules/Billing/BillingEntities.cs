using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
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

public static class BillingDb
{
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

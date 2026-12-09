using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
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

public static class BillingDb
{
    public static DbSet<OrderCharge> OrderCharges(this AppDbContext db) => db.Set<OrderCharge>();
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

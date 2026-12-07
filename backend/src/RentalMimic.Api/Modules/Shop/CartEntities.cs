using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// A customer login's cart (M13): one branch and one period, as an order has, and lines whose
/// units are held for 15 minutes at a time, each line by a hold group of its own. A login has at
/// most one cart. The times are instants; the branch's clock gives their local time.
/// </summary>
public sealed class Cart : AuditableEntity
{
    public int Id { get; set; }

    /// <summary>The customer login whose cart it is.</summary>
    public int UserId { get; set; }

    public int BranchId { get; set; }

    public DateTimeOffset PickupAt { get; set; }

    public DateTimeOffset ReturnAt { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public List<CartLine> Lines { get; set; } = [];
}

/// <summary>A product and how many of it, and the hold that keeps them: the live one, or the last.</summary>
public sealed class CartLine
{
    public int Id { get; set; }

    public int CartId { get; set; }

    public int ProductId { get; set; }

    public int Quantity { get; set; }

    public Guid? HoldGroupId { get; set; }
}

internal static class CartDb
{
    public static DbSet<Cart> Carts(this AppDbContext db) => db.Set<Cart>();

    public static DbSet<CartLine> CartLines(this AppDbContext db) => db.Set<CartLine>();
}

internal sealed class CartConfiguration : IEntityTypeConfiguration<Cart>
{
    public void Configure(EntityTypeBuilder<Cart> cart)
    {
        cart.ToTable("Carts", table => table.HasCheckConstraint("CK_Carts_Period", "[ReturnAt] > [PickupAt]"));
        cart.HasIndex(c => c.UserId).IsUnique();
        cart.Property(c => c.RowVersion).IsRowVersion();
        cart.HasOne<AppUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
        cart.HasOne<Branch>().WithMany().HasForeignKey(c => c.BranchId).OnDelete(DeleteBehavior.Restrict);
        cart.HasMany(c => c.Lines).WithOne().HasForeignKey(l => l.CartId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CartLineConfiguration : IEntityTypeConfiguration<CartLine>
{
    public void Configure(EntityTypeBuilder<CartLine> line)
    {
        line.ToTable("CartLines", table =>
            table.HasCheckConstraint("CK_CartLines_Quantity", $"[Quantity] BETWEEN 1 AND {ShopCartRules.MaxUnits}"));
        line.HasIndex(l => new { l.CartId, l.ProductId }).IsUnique();
        line.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

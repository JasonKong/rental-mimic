using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Customers;

internal static class CustomersDb
{
    public static DbSet<Customer> Customers(this AppDbContext db) => db.Set<Customer>();
}

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> customer)
    {
        customer.ToTable("Customers", table => table.HasCheckConstraint(
            "CK_Customers_DiscountPercent",
            "[DiscountPercent] >= 0 AND [DiscountPercent] <= 50 AND ([Type] = 'Account' OR [DiscountPercent] = 0)"));
        customer.Property(c => c.Code).HasMaxLength(14).IsUnicode(false).HasComputedColumnSql(CustomerCode.Sql, stored: true);
        customer.HasIndex(c => c.Code).IsUnique();
        customer.Property(c => c.Name).HasMaxLength(100);
        customer.HasIndex(c => new { c.Name, c.Id });
        customer.Property(c => c.Type).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        customer.Property(c => c.DiscountPercent).HasPrecision(5, 2);
        customer.Property(c => c.Email).HasMaxLength(254);
        customer.Property(c => c.Phone).HasMaxLength(30).IsUnicode(false);
        customer.Property(c => c.RowVersion).IsRowVersion();
    }
}

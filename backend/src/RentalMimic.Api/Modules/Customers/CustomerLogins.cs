using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.Api.Modules.Customers;

/// <summary>
/// The link from a customer login (M12) to its customer, which belongs to this module: a user of
/// kind <see cref="UserKind.Customer"/> may point at one customer, no customer has two logins, and
/// a staff user never points at one.
/// </summary>
internal sealed class CustomerLoginConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> user)
    {
        user.ToTable("Users", table => table.HasCheckConstraint(
            "CK_Users_CustomerLogin", "[Kind] = 'Customer' OR [CustomerId] IS NULL"));
        user.HasOne<Customer>().WithOne().HasForeignKey<AppUser>(u => u.CustomerId).OnDelete(DeleteBehavior.Restrict);
        user.HasIndex(u => u.CustomerId).IsUnique().HasFilter("[CustomerId] IS NOT NULL");
    }
}

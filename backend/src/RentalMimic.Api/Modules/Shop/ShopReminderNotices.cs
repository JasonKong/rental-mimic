using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// Tells a customer about a coming pickup or return (M19), with the Shop module's emails. It goes
/// to the email staff recorded for the customer, or else to the customer's online login.
/// </summary>
internal sealed class ShopReminderNotices(AppDbContext db, ShopEmails emails) : IReminderNotices
{
    public async Task<bool> SendAsync(Order order, ReminderKind kind, DateTimeOffset now, CancellationToken ct)
    {
        var customer = await db.Set<Customer>().AsNoTracking().SingleAsync(c => c.Id == order.CustomerId, ct);
        var to = customer.Email;
        if (string.IsNullOrWhiteSpace(to))
        {
            to = await db.Users.AsNoTracking().Where(u => u.CustomerId == order.CustomerId).Select(u => u.Email).SingleOrDefaultAsync(ct);
        }

        if (string.IsNullOrWhiteSpace(to))
        {
            return false;
        }

        var branch = await db.Set<Branch>().AsNoTracking().SingleAsync(b => b.Id == order.BranchId, ct);
        var at = kind == ReminderKind.PickupTomorrow ? order.PickupAt : order.ReturnAt;
        emails.QueueReminder(to, customer.Name, kind, order.Number, branch, at);
        return true;
    }
}

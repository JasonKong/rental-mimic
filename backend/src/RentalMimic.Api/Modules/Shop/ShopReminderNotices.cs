using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Sms;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// Tells a customer about a coming pickup or return (M19), with the Shop module's emails. It goes
/// to the email staff recorded for the customer, or else to the customer's online login; and by
/// text to the customer's phone number when there is one (M22).
/// </summary>
internal sealed class ShopReminderNotices(AppDbContext db, ShopEmails emails, SmsOutbox texts) : IReminderNotices
{
    public async Task<bool> SendAsync(Order order, ReminderKind kind, DateTimeOffset now, CancellationToken ct)
    {
        var customer = await db.Set<Customer>().AsNoTracking().SingleAsync(c => c.Id == order.CustomerId, ct);
        var to = customer.Email;
        if (string.IsNullOrWhiteSpace(to))
        {
            to = await db.Users.AsNoTracking().Where(u => u.CustomerId == order.CustomerId).Select(u => u.Email).SingleOrDefaultAsync(ct);
        }

        var phone = customer.Phone;
        if (string.IsNullOrWhiteSpace(to) && string.IsNullOrWhiteSpace(phone))
        {
            return false;
        }

        var branch = await db.Set<Branch>().AsNoTracking().SingleAsync(b => b.Id == order.BranchId, ct);
        var at = kind == ReminderKind.ReturnTomorrow || kind == ReminderKind.ReturnOverdue ? order.ReturnAt : order.PickupAt;
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var when = ShopEmails.When(BranchTime.AtBranch(at, branch.TimeZoneId));
            var text = kind switch
            {
                ReminderKind.PickupTomorrow => $"booking {order.Number} is ready for pickup on {when}.",
                ReminderKind.ReturnTomorrow => $"booking {order.Number} is due back on {when}.",
                ReminderKind.ReturnOverdue => $"booking {order.Number} was due back on {when}. Please return it.",
                _ => $"quote {order.Number} is good until {order.QuoteValidUntil.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)}.",
            };
            texts.Queue(phone.Trim(), ShopEmails.Purposes.Reminder, $"Mimic Hire {branch.Name}: {text} Call {branch.Phone}.", now);
        }

        if (string.IsNullOrWhiteSpace(to))
        {
            return true;
        }

        var day = BranchTime.AtBranch(at, branch.TimeZoneId).DayOfWeek;
        var hours = await db.Set<BranchOpeningHours>().AsNoTracking().SingleOrDefaultAsync(h => h.BranchId == branch.Id && h.DayOfWeek == day, ct);
        if (kind == ReminderKind.QuoteLapsing)
        {
            emails.QueueQuoteLapsing(to, customer.Name, order.Number, branch, order.QuoteValidUntil);
        }
        else
        {
            emails.QueueReminder(to, customer.Name, kind, order.Number, branch, at, hours, online: order.Source == OrderSource.Online);
        }

        return true;
    }
}

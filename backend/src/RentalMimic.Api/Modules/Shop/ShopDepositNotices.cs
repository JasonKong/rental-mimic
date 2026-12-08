using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>Tells the customer what the deposit job did (M14), with the Shop module's emails.</summary>
internal sealed class ShopDepositNotices(AppDbContext db, ShopEmails emails) : IDepositNotices
{
    public async Task OrderCancelledAsync(Order order, int loginId, DateTimeOffset now, CancellationToken ct)
    {
        var user = await db.Users.SingleAsync(u => u.Id == loginId, ct);
        if (string.IsNullOrEmpty(user.Email))
        {
            return;
        }

        emails.QueueOrderCancelled(user, await ShopOrderEndpoints.ToResponseAsync(db, order, now, ct), depositNotPaid: true);
    }
}

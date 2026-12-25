using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>Tells a customer their invoice is ready (M16), with the Shop module's emails.</summary>
internal sealed class ShopInvoiceNotices(AppDbContext db, ShopEmails emails) : IInvoiceNotices
{
    public async Task InvoiceIssuedAsync(int customerId, string orderNumber, string invoiceNumber, Money total, CancellationToken ct)
    {
        var logins = await db.Users
            .Where(u => u.Kind == UserKind.Customer && u.CustomerId == customerId && u.IsActive && u.EmailConfirmed && u.Email != null)
            .ToListAsync(ct);
        foreach (var login in logins)
        {
            emails.QueueInvoice(login, orderNumber, invoiceNumber, total);
        }
    }

    public async Task CreditNoteIssuedAsync(
        int customerId, string orderNumber, string creditNoteNumber, Money total, string reason, Money owedBack, CancellationToken ct)
    {
        var logins = await db.Users
            .Where(u => u.Kind == UserKind.Customer && u.CustomerId == customerId && u.IsActive && u.EmailConfirmed && u.Email != null)
            .ToListAsync(ct);
        foreach (var login in logins)
        {
            emails.QueueCreditNote(login, orderNumber, creditNoteNumber, total, reason, owedBack);
        }
    }

    public async Task DebitNoteIssuedAsync(
        int customerId, string orderNumber, string debitNoteNumber, Money total, string reason, Money owed, CancellationToken ct)
    {
        var logins = await db.Users
            .Where(u => u.Kind == UserKind.Customer && u.CustomerId == customerId && u.IsActive && u.EmailConfirmed && u.Email != null)
            .ToListAsync(ct);
        foreach (var login in logins)
        {
            emails.QueueDebitNote(login, orderNumber, debitNoteNumber, total, reason, owed);
        }
    }
}

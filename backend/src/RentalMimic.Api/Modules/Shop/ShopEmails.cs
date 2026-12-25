using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// The account emails (M12), queued in the outbox; each goes out with the save of the change it
/// belongs to. Their links point at the storefront's pages under <c>/account</c>.
/// </summary>
public sealed class ShopEmails(EmailOutbox outbox, IOptions<EmailOptions> options)
{
    public const string ConfirmPath = "/account/confirm";
    public const string ForgotPath = "/account/forgot";
    public const string ResetPath = "/account/reset";
    public const string OrdersPath = "/account/orders";

    /// <summary>What each email is for, as the outbox, its logs and its traces name it.</summary>
    public static class Purposes
    {
        public const string ConfirmEmail = "ConfirmEmail";
        public const string AccountExists = "AccountExists";
        public const string StaffAddress = "StaffAddress";
        public const string ResetPassword = "ResetPassword";
        public const string AccountClosed = "AccountClosed";
        public const string OrderConfirmed = "OrderConfirmed";
        public const string OrderCancelled = "OrderCancelled";
        public const string InvoiceIssued = "InvoiceIssued";
        public const string CreditNoteIssued = "CreditNoteIssued";
        public const string DebitNoteIssued = "DebitNoteIssued";
        public const string Reminder = "Reminder";
    }

    /// <summary>The link to confirm a new login's email, with the token that proves it came from the email.</summary>
    public string ConfirmLink(AppUser user, string token) => options.Value.Link(
        ConfirmPath, new Dictionary<string, string> { ["id"] = user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ["token"] = token });

    public void QueueConfirmEmail(AppUser user, string token) => outbox.Queue(
        user.Email!,
        Purposes.ConfirmEmail,
        new EmailBuilder("Confirm your email for Mimic Hire")
            .Paragraph(Greeting(user.DisplayName))
            .Paragraph("Thanks for opening an account with Mimic Hire. Confirm your email address to finish:")
            .Link("Confirm your email", ConfirmLink(user, token))
            .Paragraph("The link works for 3 days, once. If you did not open an account, you can ignore this email.")
            .Build());

    public void QueueResetPassword(AppUser user, string token) => outbox.Queue(
        user.Email!,
        Purposes.ResetPassword,
        new EmailBuilder("Reset your Mimic Hire password")
            .Paragraph(Greeting(user.DisplayName))
            .Paragraph("Someone, perhaps you, asked to reset the password of your Mimic Hire account. To choose a new one:")
            .Link("Choose a new password", options.Value.Link(ResetPath, new Dictionary<string, string>
            {
                ["id"] = user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["token"] = token,
            }))
            .Paragraph("The link works for 1 hour, once, and signs you out everywhere. If you did not ask, you can ignore this email: your password has not changed.")
            .Build());

    /// <summary>To a registration with the address of a customer login that is already confirmed.</summary>
    public void QueueAccountExists(string to) => outbox.Queue(
        to,
        Purposes.AccountExists,
        new EmailBuilder("You already have a Mimic Hire account")
            .Paragraph(Greeting(null))
            .Paragraph("Someone, perhaps you, tried to open a Mimic Hire account with this email address, but it already has one.")
            .Paragraph("If you have forgotten your password, you can set a new one:")
            .Link("Reset your password", options.Value.Link(ForgotPath, new Dictionary<string, string>()))
            .Paragraph("If it was not you, you can ignore this email: nothing has changed.")
            .Build());

    /// <summary>To a registration with the address of a customer login that is closed or locked.</summary>
    public void QueueAccountClosed(string to) => outbox.Queue(
        to,
        Purposes.AccountClosed,
        new EmailBuilder("Your Mimic Hire account is closed")
            .Paragraph(Greeting(null))
            .Paragraph("Someone, perhaps you, tried to open a Mimic Hire account with this email address. It already has an account, which is closed or locked.")
            .Paragraph("A Mimic Hire branch can open it again for you. If it was not you, you can ignore this email: nothing has changed.")
            .Build());

    /// <summary>To a registration with a staff user's address, which cannot sign in to the storefront.</summary>
    public void QueueStaffAddress(string to) => outbox.Queue(
        to,
        Purposes.StaffAddress,
        new EmailBuilder("This address cannot be used on the Mimic Hire website")
            .Paragraph(Greeting(null))
            .Paragraph(
                "Someone, perhaps you, tried to open an account on the Mimic Hire website with this email address. "
                + "It belongs to a Mimic Hire staff login, so it cannot also sign in to the website.")
            .Paragraph("To hire as a customer, register with another address. If it was not you, you can ignore this email: nothing has changed.")
            .Build());

    /// <summary>
    /// To a customer who placed an order on the storefront (M13): what, where and when, and the
    /// total to pay at the branch; from M14, the deposit to pay first and by when.
    /// </summary>
    public void QueueOrderConfirmed(AppUser user, ShopOrderResponse order)
    {
        var deposit = order.Deposit;
        var email = new EmailBuilder($"Your Mimic Hire booking {order.Number}")
            .Paragraph(Greeting(user.DisplayName))
            .Paragraph(deposit is null
                ? $"Thanks for booking with Mimic Hire. Booking {order.Number} is reserved for you, and you pay at the branch when you pick it up."
                : $"Thanks for booking with Mimic Hire. Booking {order.Number} is reserved for you. To keep it, pay the deposit of {deposit.Amount.Amount} {deposit.Amount.Currency} by {When(deposit.PayBy)}; if it is not paid by then, the booking is cancelled. You pay the rest at the branch when you pick it up.")
            .Paragraph($"Branch: {order.Branch.Name}, {order.Branch.AddressLine}, {order.Branch.City} {order.Branch.Postcode}. Phone {order.Branch.Phone}.")
            .Paragraph($"Pickup: {When(order.PickupAt)}. Return: {When(order.ReturnAt)}. Times are the branch's.");
        foreach (var line in order.Lines)
        {
            email.Paragraph($"{line.Quantity} × {line.Name}: {line.Net.Amount} {line.Net.Currency}");
        }

        outbox.Queue(
            user.Email!,
            Purposes.OrderConfirmed,
            (deposit is null
                ? email.Paragraph($"Total to pay at the branch: {order.Total.Amount} {order.Total.Currency}, including {order.Tax.Amount} {order.Tax.Currency} tax.")
                : email.Paragraph(
                    $"Total: {order.Total.Amount} {order.Total.Currency}, including {order.Tax.Amount} {order.Tax.Currency} tax. "
                    + $"Deposit: {deposit.Amount.Amount} {deposit.Amount.Currency}. "
                    + $"Left to pay at the branch: {deposit.PayAtBranch.Amount} {deposit.PayAtBranch.Currency}."))
                .Link(deposit is null ? "See your booking" : "Pay the deposit", options.Value.Link($"{OrdersPath}/{order.Number}", new Dictionary<string, string>()))
                .Build());
    }

    /// <summary>To a customer who cancelled an order on the storefront (M13).</summary>
    /// <summary>
    /// An online order cancelled by its customer, or by the deposit job when the deposit was not
    /// paid in time (M14). A deposit that was paid is refunded to the card it was paid with.
    /// </summary>
    public void QueueOrderCancelled(AppUser user, ShopOrderResponse order, bool depositNotPaid = false)
    {
        var email = new EmailBuilder($"Your Mimic Hire booking {order.Number} is cancelled")
            .Paragraph(Greeting(user.DisplayName))
            .Paragraph(depositNotPaid
                ? $"Booking {order.Number} at {order.Branch.Name}, for pickup {When(order.PickupAt)}, is cancelled, because its deposit was not paid in time. Nothing is owed for it."
                : $"Booking {order.Number} at {order.Branch.Name}, for pickup {When(order.PickupAt)}, is cancelled, as you asked. Nothing is owed for it.");
        if (order.Deposit is { Status: PaymentStatus.Paid or PaymentStatus.Refunding or PaymentStatus.Refunded } paid)
        {
            email.Paragraph(
                $"The deposit you paid, {paid.Amount.Amount} {paid.Amount.Currency}, is refunded to the card you paid with. Your bank can take up to 10 days to show it.");
        }

        outbox.Queue(
            user.Email!,
            Purposes.OrderCancelled,
            email
                .Paragraph(depositNotPaid
                    ? $"To hire the equipment after all, book again, or call the branch on {order.Branch.Phone}."
                    : $"If you did not cancel it, call the branch on {order.Branch.Phone}.")
                .Link("See your bookings", options.Value.Link(OrdersPath, new Dictionary<string, string>()))
                .Build());
    }

    /// <summary>To a customer whose order was closed with an invoice (M16).</summary>
    public void QueueInvoice(AppUser user, string orderNumber, string invoiceNumber, Money total) => outbox.Queue(
        user.Email!,
        Purposes.InvoiceIssued,
        new EmailBuilder($"Your Mimic Hire invoice {invoiceNumber}")
            .Paragraph(Greeting(user.DisplayName))
            .Paragraph($"Your booking {orderNumber} is closed. Invoice {invoiceNumber} is for {total.Amount} {total.Currency}, with tax. Nothing more is owed.")
            .Link("See your invoice", options.Value.Link($"{OrdersPath}/{orderNumber}/invoice", new Dictionary<string, string>()))
            .Build());

    /// <summary>To a customer whose invoice got a credit note (M21).</summary>
    public void QueueCreditNote(AppUser user, string orderNumber, string creditNoteNumber, Money total, string reason, Money owedBack) => outbox.Queue(
        user.Email!,
        Purposes.CreditNoteIssued,
        new EmailBuilder($"Your Mimic Hire credit note {creditNoteNumber}")
            .Paragraph(Greeting(user.DisplayName))
            .Paragraph($"We have taken {total.Amount} {total.Currency}, with tax, off the invoice of your booking {orderNumber}: {reason}")
            .Paragraph(owedBack.Amount == "0.00"
                ? "No money is to be given back."
                : $"We owe you {owedBack.Amount} {owedBack.Currency}. The branch will give it back.")
            .Link("See your booking", options.Value.Link($"{OrdersPath}/{orderNumber}", new Dictionary<string, string>()))
            .Build());

    public void QueueDebitNote(AppUser user, string orderNumber, string debitNoteNumber, Money total, string reason, Money owed) => outbox.Queue(
        user.Email!,
        Purposes.DebitNoteIssued,
        new EmailBuilder($"Your Mimic Hire debit note {debitNoteNumber}")
            .Paragraph(Greeting(user.DisplayName))
            .Paragraph($"We have added {total.Amount} {total.Currency}, with tax, to the invoice of your booking {orderNumber}: {reason}")
            .Paragraph(owed.Amount == "0.00"
                ? "Nothing more is to be paid."
                : $"You now owe {owed.Amount} {owed.Currency}. Please pay it at the branch.")
            .Link("See your booking", options.Value.Link($"{OrdersPath}/{orderNumber}", new Dictionary<string, string>()))
            .Build());

    /// <summary>A reminder about a pickup or a return (M19), to the customer's email, with times in the branch's time zone.</summary>
    public void QueueReminder(
        string to, string? name, ReminderKind kind, string orderNumber, Branch branch, DateTimeOffset at, BranchOpeningHours? hours, bool online)
    {
        var local = BranchTime.AtBranch(at, branch.TimeZoneId);
        var (subject, line) = kind switch
        {
            ReminderKind.PickupTomorrow => (
                $"Pick up your hire from Mimic Hire {branch.Name} tomorrow",
                $"Your booking {orderNumber} is ready for pickup at {branch.Name} on {When(local)}."),
            ReminderKind.ReturnTomorrow => (
                $"Your hire {orderNumber} is due back tomorrow",
                $"Your booking {orderNumber} is due back at {branch.Name} on {When(local)}."),
            _ => (
                $"Your hire {orderNumber} is overdue",
                $"Your booking {orderNumber} was due back at {branch.Name} on {When(local)} and has not been returned. Please return it, or call the branch on {branch.Phone}."),
        };
        var email = new EmailBuilder(subject).Paragraph(Greeting(name)).Paragraph(line);
        if (hours is not null)
        {
            email.Paragraph($"{branch.Name} is open that day from {Clock(hours.OpensAt)} to {Clock(hours.ClosesAt)}.");
        }

        email.Paragraph($"The branch is at {branch.AddressLine}, {branch.City}. Call it on {branch.Phone} if your plans have changed.");
        if (online)
        {
            email.Link("See your booking", options.Value.Link($"{OrdersPath}/{orderNumber}", new Dictionary<string, string>()));
        }

        outbox.Queue(to, Purposes.Reminder, email.Build());
    }

    /// <summary>A quote that can be confirmed for only a day or so more (M22).</summary>
    public void QueueQuoteLapsing(string to, string? name, string orderNumber, Branch branch, DateOnly validUntil) => outbox.Queue(
        to,
        Purposes.Reminder,
        new EmailBuilder($"Your quote {orderNumber} from Mimic Hire ends soon")
            .Paragraph(Greeting(name))
            .Paragraph($"Your quote {orderNumber} from {branch.Name} is good until {validUntil.ToString("ddd d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}.")
            .Paragraph($"To book it, call the branch on {branch.Phone}.")
            .Build());

    private static string Clock(TimeOnly time) => time.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A time as the branch's clock shows it, such as "Tue 2 Mar 2027, 8:00 AM".</summary>
    internal static string When(DateTimeOffset atBranch) =>
        atBranch.ToString("ddd d MMM yyyy, h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

    private static string Greeting(string? name) => string.IsNullOrWhiteSpace(name) ? "Kia ora," : $"Kia ora {name},";
}

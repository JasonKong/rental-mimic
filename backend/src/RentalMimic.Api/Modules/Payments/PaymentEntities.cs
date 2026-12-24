using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>Where an online order's deposit stands (M14).</summary>
public enum PaymentStatus
{
    /// <summary>Waiting to be paid, until <see cref="Payment.PayBy"/>.</summary>
    Pending,

    Paid,

    /// <summary>Not paid in time: its order is cancelled.</summary>
    Expired,

    /// <summary>Paid, and its order cancelled: the refund is being made, or tried again.</summary>
    Refunding,

    Refunded,

    /// <summary>Every try to refund it failed; staff see it on the order.</summary>
    RefundFailed,
}

/// <summary>Who takes the money: Stripe in its test mode, or the fake that development and CI use.</summary>
public enum PaymentProvider
{
    Fake,
    Stripe,
}

/// <summary>
/// An online order's deposit (M14): how much, by when, and how far it has got with the provider.
/// One an order; staff orders and online orders placed before M14 have none.
/// </summary>
public sealed class Payment : AuditableEntity
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public decimal Amount { get; set; }

    public Currency Currency { get; set; }

    public PaymentStatus Status { get; set; }

    public PaymentProvider Provider { get; set; }

    /// <summary>The provider's checkout session, once one is made; a new one replaces an expired one.</summary>
    public string? SessionId { get; set; }

    /// <summary>The provider's page where the customer pays, while the session lasts.</summary>
    public string? CheckoutUrl { get; set; }

    /// <summary>The provider's payment, known once it is paid; a refund names it.</summary>
    public string? PaymentIntentId { get; set; }

    /// <summary>
    /// How much of a paid deposit has gone back to the card for money the branch owed (M22). The
    /// deposit stays <c>Paid</c>: each of these is also a refund on the order.
    /// </summary>
    public decimal ReturnedToCard { get; set; }

    public DateTimeOffset PayBy { get; set; }

    public DateTimeOffset? PaidAt { get; set; }

    public DateTimeOffset? RefundedAt { get; set; }

    public int RefundAttempts { get; set; }

    public DateTimeOffset? NextRefundAt { get; set; }

    /// <summary>What the provider said when the last refund failed.</summary>
    public string? LastError { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// A provider's event the webhook has handled (M14), kept so a repeated delivery changes nothing.
/// Written in the same transaction as what the event changed.
/// </summary>
public sealed class PaymentWebhookEvent : IInsertOnly
{
    /// <summary>The provider's own ID for the event, such as <c>evt_…</c>.</summary>
    public string EventId { get; init; } = string.Empty;

    public string Type { get; init; } = string.Empty;

    public DateTimeOffset ReceivedAt { get; init; }
}

public static class PaymentsDb
{
    public static DbSet<Payment> Payments(this AppDbContext db) => db.Set<Payment>();

    public static DbSet<PaymentWebhookEvent> PaymentWebhookEvents(this AppDbContext db) => db.Set<PaymentWebhookEvent>();
}

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public const int MaxErrorLength = 500;

    public void Configure(EntityTypeBuilder<Payment> payment)
    {
        payment.ToTable("Payments", table =>
        {
            table.HasCheckConstraint("CK_Payments_Status", $"[Status] IN ({All<PaymentStatus>()})");
            table.HasCheckConstraint("CK_Payments_Provider", $"[Provider] IN ({All<PaymentProvider>()})");
            table.HasCheckConstraint("CK_Payments_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_Payments_RefundAttempts", "[RefundAttempts] >= 0");
        });
        payment.HasIndex(p => p.OrderId).IsUnique();
        payment.HasIndex(p => p.SessionId).IsUnique().HasFilter("[SessionId] IS NOT NULL");

        // A refund's event names the payment by the provider's payment ID.
        payment.HasIndex(p => p.PaymentIntentId).IsUnique().HasFilter("[PaymentIntentId] IS NOT NULL");

        // The deposit job finds unpaid deposits past their time and refunds that are due.
        payment.HasIndex(p => new { p.Status, p.PayBy });
        payment.Property(p => p.Amount).HasPrecision(19, 2);
        payment.Property(p => p.ReturnedToCard).HasPrecision(19, 2);
        payment.Property(p => p.Currency).HasConversion<string>().HasMaxLength(3).IsUnicode(false);
        payment.Property(p => p.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        payment.Property(p => p.Provider).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        payment.Property(p => p.SessionId).HasMaxLength(255).IsUnicode(false);
        payment.Property(p => p.CheckoutUrl).HasMaxLength(2048).IsUnicode(false);
        payment.Property(p => p.PaymentIntentId).HasMaxLength(255).IsUnicode(false);
        payment.Property(p => p.LastError).HasMaxLength(MaxErrorLength);
        payment.Property(p => p.RowVersion).IsRowVersion();
        payment.HasOne<Order>().WithMany().HasForeignKey(p => p.OrderId).OnDelete(DeleteBehavior.Restrict);
    }

    private static string All<TEnum>()
        where TEnum : struct, Enum =>
        string.Join(", ", Enum.GetValues<TEnum>().Select(v => $"'{v}'"));
}

internal sealed class PaymentWebhookEventConfiguration : IEntityTypeConfiguration<PaymentWebhookEvent>
{
    public const int MaxEventIdLength = 255;

    public const int MaxTypeLength = 100;

    public void Configure(EntityTypeBuilder<PaymentWebhookEvent> webhookEvent)
    {
        webhookEvent.ToTable("PaymentWebhookEvents");
        webhookEvent.HasKey(e => e.EventId);
        webhookEvent.Property(e => e.EventId).HasMaxLength(MaxEventIdLength).IsUnicode(false);
        webhookEvent.Property(e => e.Type).HasMaxLength(MaxTypeLength).IsUnicode(false);
    }
}

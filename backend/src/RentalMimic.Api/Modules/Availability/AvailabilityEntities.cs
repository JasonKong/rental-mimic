using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Availability;

public enum BookingKind
{
    /// <summary>A short reservation while an order is being put together; it expires.</summary>
    Hold,

    /// <summary>The units an order has reserved or checked out (M5).</summary>
    Order,

    /// <summary>A manager taking units out of use for a period.</summary>
    Maintenance,
}

public enum BookingStatus
{
    Active,
    Released,
}

/// <summary>
/// One asset taken for a period. The period is half-open, <c>[StartAt, EndAt)</c>, and the asset
/// stays blocked until <c>BlockedUntil</c>, which adds the product's turnaround. Bookings made by
/// one request share a <c>GroupId</c>. Releasing a booking, and ending an order's booking at its
/// actual return, are the only changes made to it.
/// </summary>
public sealed class Booking : AuditableEntity
{
    public int Id { get; set; }

    public Guid GroupId { get; set; }

    public int AssetId { get; set; }

    public BookingKind Kind { get; set; }

    public DateTimeOffset StartAt { get; set; }

    public DateTimeOffset EndAt { get; set; }

    /// <summary><c>EndAt</c> plus the product's turnaround when the booking was made.</summary>
    public DateTimeOffset BlockedUntil { get; set; }

    public BookingStatus Status { get; set; } = BookingStatus.Active;

    /// <summary>Set for holds only: after this instant the hold no longer counts.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>Set for order bookings only (M5).</summary>
    public int? OrderLineId { get; set; }

    public string? Note { get; set; }
}

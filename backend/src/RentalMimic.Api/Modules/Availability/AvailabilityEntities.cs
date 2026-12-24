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

    /// <summary>
    /// Units moving to another branch (M8): from the planned dispatch, and without end until they
    /// are received; see <see cref="TransferBookings.OpenEnd"/>.
    /// </summary>
    Transfer,
}

public static class TransferBookings
{
    /// <summary>
    /// The <c>BlockedUntil</c> of a transfer's booking until its units are received: no hold, order
    /// or block can take them after the dispatch. A day short of the largest value, so it can still
    /// be shown at any branch's offset.
    /// </summary>
    public static readonly DateTimeOffset OpenEnd = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
}

/// <summary>Why a maintenance block was made (M19). A block with no purpose is ordinary maintenance.</summary>
public enum BookingPurpose
{
    /// <summary>A scheduled service of the unit; the block's end, once passed, counts as its last service.</summary>
    Service,

    /// <summary>The days a repair is scheduled for (M22); released when it starts or is cancelled.</summary>
    Repair,
}

public enum BookingStatus
{
    Active,
    Released,
}

/// <summary>
/// One asset taken for a period. The period is half-open, <c>[StartAt, EndAt)</c>, and the asset
/// stays blocked until <c>BlockedUntil</c>, which adds the product's turnaround. Bookings made by
/// one request share a <c>GroupId</c>. Releasing a booking, ending an order's booking at its
/// actual return, and moving a transfer's booking to its actual dispatch and receipt are the only
/// changes made to it.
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

    /// <summary>Set for maintenance blocks only (M19): <see cref="BookingPurpose.Service"/> for a scheduled service.</summary>
    public BookingPurpose? Purpose { get; set; }
}

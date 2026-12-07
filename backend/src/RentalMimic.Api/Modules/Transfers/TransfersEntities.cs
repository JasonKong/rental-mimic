using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Transfers;

public enum TransferStatus
{
    Requested,
    InTransit,
    Received,
    Cancelled,
}

/// <summary>Transfer numbers: <c>TRF-</c> and the ID padded to five digits, longer once the IDs are.</summary>
public static class TransferNumber
{
    /// <summary>Deterministic, so the database can store and index the column.</summary>
    public const string Sql =
        "'TRF-' + RIGHT(REPLICATE('0', 5) + CONVERT(varchar(10), [Id]), IIF([Id] > 99999, LEN(CONVERT(varchar(10), [Id])), 5))";
}

/// <summary>
/// A move of 1 to 20 assets from one branch to another (M8). The planned times are instants;
/// <see cref="DispatchDate"/> is the dispatch's date at the source and <see cref="ArriveDate"/> the
/// arrival's at the destination. The actual times are set by the actions that record them.
/// </summary>
public sealed class Transfer : AuditableEntity
{
    public int Id { get; set; }

    /// <summary>Computed by the database from the ID, such as <c>TRF-00042</c>.</summary>
    public string Number { get; private set; } = string.Empty;

    public int FromBranchId { get; set; }

    public int ToBranchId { get; set; }

    public TransferStatus Status { get; set; } = TransferStatus.Requested;

    public DateTimeOffset DispatchAt { get; set; }

    public DateTimeOffset ArriveAt { get; set; }

    public DateOnly DispatchDate { get; set; }

    public DateOnly ArriveDate { get; set; }

    public DateTimeOffset? DispatchedAt { get; set; }

    public int? DispatchedBy { get; set; }

    public DateTimeOffset? ReceivedAt { get; set; }

    public int? ReceivedBy { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }

    public int? CancelledBy { get; set; }

    public string? CancelReason { get; set; }

    public string? Note { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public List<TransferAsset> Assets { get; set; } = [];
}

/// <summary>One unit of a transfer, with the booking that holds it from the dispatch until it is received.</summary>
public sealed class TransferAsset
{
    public int Id { get; set; }

    public int TransferId { get; set; }

    public int AssetId { get; set; }

    public int BookingId { get; set; }
}

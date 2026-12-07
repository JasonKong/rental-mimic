using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Transfers;

internal static class TransfersDb
{
    public static DbSet<Transfer> Transfers(this AppDbContext db) => db.Set<Transfer>();

    public static DbSet<TransferAsset> TransferAssets(this AppDbContext db) => db.Set<TransferAsset>();
}

internal sealed class TransferConfiguration : IEntityTypeConfiguration<Transfer>
{
    public const int MaxNoteLength = 200;

    public void Configure(EntityTypeBuilder<Transfer> transfer)
    {
        var statuses = string.Join(", ", Enum.GetValues<TransferStatus>().Select(s => $"'{s}'"));
        transfer.ToTable("Transfers", table =>
        {
            table.HasCheckConstraint("CK_Transfers_Status", $"[Status] IN ({statuses})");
            table.HasCheckConstraint("CK_Transfers_Branches", "[ToBranchId] <> [FromBranchId]");
            table.HasCheckConstraint("CK_Transfers_Period", "[ArriveAt] > [DispatchAt]");

            // The actual times, and who recorded them, come with the statuses that record them, and
            // a receipt follows its dispatch. NULL is spelled out: a check constraint lets an
            // unknown result through.
            table.HasCheckConstraint(
                "CK_Transfers_Actuals",
                "(([Status] IN ('InTransit', 'Received') AND [DispatchedAt] IS NOT NULL AND [DispatchedBy] IS NOT NULL)"
                + " OR ([Status] IN ('Requested', 'Cancelled') AND [DispatchedAt] IS NULL AND [DispatchedBy] IS NULL))"
                + " AND (([Status] = 'Received' AND [ReceivedAt] IS NOT NULL AND [ReceivedBy] IS NOT NULL AND [ReceivedAt] > [DispatchedAt])"
                + " OR ([Status] <> 'Received' AND [ReceivedAt] IS NULL AND [ReceivedBy] IS NULL))"
                + " AND (([Status] = 'Cancelled' AND [CancelledAt] IS NOT NULL AND [CancelledBy] IS NOT NULL)"
                + " OR ([Status] <> 'Cancelled' AND [CancelledAt] IS NULL AND [CancelledBy] IS NULL AND [CancelReason] IS NULL))");
        });
        transfer.Property(t => t.Number).HasMaxLength(14).IsUnicode(false).HasComputedColumnSql(TransferNumber.Sql, stored: true);
        transfer.HasIndex(t => t.Number).IsUnique();
        transfer.Property(t => t.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        transfer.Property(t => t.CancelReason).HasMaxLength(MaxNoteLength);
        transfer.Property(t => t.Note).HasMaxLength(MaxNoteLength);
        transfer.Property(t => t.RowVersion).IsRowVersion();

        // The lists and the branch board look for a branch's transfers out by dispatch date, and its
        // transfers in by arrival date.
        transfer.HasIndex(t => new { t.FromBranchId, t.Status, t.DispatchDate });
        transfer.HasIndex(t => new { t.ToBranchId, t.Status, t.ArriveDate });

        transfer.HasOne<Branch>().WithMany().HasForeignKey(t => t.FromBranchId).OnDelete(DeleteBehavior.Restrict);
        transfer.HasOne<Branch>().WithMany().HasForeignKey(t => t.ToBranchId).OnDelete(DeleteBehavior.Restrict);
        transfer.HasOne<AppUser>().WithMany().HasForeignKey(t => t.DispatchedBy).OnDelete(DeleteBehavior.Restrict);
        transfer.HasOne<AppUser>().WithMany().HasForeignKey(t => t.ReceivedBy).OnDelete(DeleteBehavior.Restrict);
        transfer.HasOne<AppUser>().WithMany().HasForeignKey(t => t.CancelledBy).OnDelete(DeleteBehavior.Restrict);
        transfer.HasMany(t => t.Assets).WithOne().HasForeignKey(a => a.TransferId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TransferAssetConfiguration : IEntityTypeConfiguration<TransferAsset>
{
    public void Configure(EntityTypeBuilder<TransferAsset> unit)
    {
        unit.ToTable("TransferAssets");
        unit.HasIndex(u => new { u.TransferId, u.AssetId }).IsUnique();
        unit.HasIndex(u => u.BookingId).IsUnique();
        unit.HasIndex(u => u.AssetId);
        unit.HasOne<Asset>().WithMany().HasForeignKey(u => u.AssetId).OnDelete(DeleteBehavior.Restrict);
        unit.HasOne<Booking>().WithMany().HasForeignKey(u => u.BookingId).OnDelete(DeleteBehavior.Restrict);
    }
}

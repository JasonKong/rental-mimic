using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Availability;

internal static class AvailabilityDb
{
    public static DbSet<Booking> Bookings(this AppDbContext db) => db.Set<Booking>();
}

internal sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public const int MaxNoteLength = 200;

    public void Configure(EntityTypeBuilder<Booking> booking)
    {
        booking.ToTable("Bookings", table =>
        {
            table.HasCheckConstraint("CK_Bookings_Period", "[EndAt] > [StartAt] AND [BlockedUntil] >= [EndAt]");
            table.HasCheckConstraint(
                "CK_Bookings_Expiry",
                "([Kind] = 'Hold' AND [ExpiresAt] IS NOT NULL) OR ([Kind] <> 'Hold' AND [ExpiresAt] IS NULL)");
            table.HasCheckConstraint("CK_Bookings_Purpose", "[Purpose] IS NULL OR ([Kind] = 'Maintenance' AND [Purpose] IN ('Service', 'Repair'))");
        });
        booking.Property(b => b.Purpose).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        booking.Property(b => b.Kind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        booking.Property(b => b.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        booking.Property(b => b.Note).HasMaxLength(MaxNoteLength);

        // Conflict checks and availability read only live bookings of an asset around a period.
        booking.HasIndex(b => new { b.AssetId, b.StartAt })
            .IncludeProperties(b => new { b.BlockedUntil, b.ExpiresAt })
            .HasFilter("[Status] = 'Active'")
            .HasDatabaseName("IX_Bookings_AssetId_StartAt_Active");
        booking.HasIndex(b => b.GroupId);

        // The background service looks for active holds that have expired.
        booking.HasIndex(b => b.ExpiresAt)
            .HasFilter("[Status] = 'Active' AND [ExpiresAt] IS NOT NULL")
            .HasDatabaseName("IX_Bookings_ExpiresAt_Active");

        booking.HasOne<Asset>().WithMany().HasForeignKey(b => b.AssetId).OnDelete(DeleteBehavior.Restrict);
    }
}

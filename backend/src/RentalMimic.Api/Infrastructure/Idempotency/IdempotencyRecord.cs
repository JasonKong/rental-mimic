using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.Api.Infrastructure.Idempotency;

/// <summary>
/// One request sent with an <c>Idempotency-Key</c>: the hash of what was asked and the response
/// that was given. While the request is still running, <c>StatusCode</c> is 0.
/// </summary>
public sealed class IdempotencyRecord
{
    public int Id { get; set; }

    public int UserId { get; set; }

    /// <summary>Compared exactly: keys differing only in case are different keys.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>SHA-256 of the method, the path and the request as the endpoint read it.</summary>
    public byte[] RequestHash { get; set; } = [];

    public int StatusCode { get; set; }

    public string? ContentType { get; set; }

    public string? ResponseBody { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal static class IdempotencyDb
{
    public static DbSet<IdempotencyRecord> IdempotencyRecords(this AppDbContext db) => db.Set<IdempotencyRecord>();
}

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public const int MaxKeyLength = 100;

    public void Configure(EntityTypeBuilder<IdempotencyRecord> record)
    {
        record.ToTable("IdempotencyRecords");
        record.Property(r => r.Key).HasMaxLength(MaxKeyLength).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        record.Property(r => r.RequestHash).HasMaxLength(32).IsFixedLength();
        record.Property(r => r.ContentType).HasMaxLength(100).IsUnicode(false);
        record.HasIndex(r => new { r.UserId, r.Key }).IsUnique();
        record.HasIndex(r => r.CreatedAt);
        record.HasOne<AppUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

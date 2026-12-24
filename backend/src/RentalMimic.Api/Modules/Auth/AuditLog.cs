using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.Api.Modules.Auth;

/// <summary>What an audit entry records (M10).</summary>
public enum AuditKind
{
    UserCreated,
    UserChanged,
    UserDisabled,
    UserEnabled,

    /// <summary>An admin set a user's password.</summary>
    PasswordSet,

    /// <summary>A user changed their own password.</summary>
    PasswordChanged,
    TwoFactorEnabled,
    TwoFactorDisabled,

    /// <summary>An admin turned off a user's two-factor sign-in.</summary>
    TwoFactorReset,
    RecoveryCodesRenewed,
    SignedIn,
    SignInFailed,
    SignedOut,

    /// <summary>A visitor opened an account on the storefront, or asked for its confirmation email again by registering (M12).</summary>
    CustomerRegistered,
    CustomerEmailConfirmed,
    CustomerPasswordReset,

    /// <summary>A customer closed their own account.</summary>
    CustomerClosed,

    /// <summary>Staff locked a customer's login.</summary>
    CustomerLocked,
    CustomerUnlocked,

    /// <summary>The daily job deleted a login whose email was never confirmed (M22).</summary>
    UnconfirmedLoginDeleted,
}

/// <summary>
/// One line of the audit log: who changed access, or who signed in. Insert-only: a trigger refuses
/// every update and delete, and <see cref="AuditInterceptor"/> refuses to save one.
/// </summary>
public sealed class AuditEntry : IInsertOnly
{
    public long Id { get; init; }

    public DateTimeOffset At { get; init; }

    public AuditKind Kind { get; init; }

    /// <summary>Who did it; none when a sign-in fails.</summary>
    public int? ActorUserId { get; init; }

    /// <summary>The user it was done to or for.</summary>
    public int? SubjectUserId { get; init; }

    /// <summary>For a sign-in, the email as it was typed.</summary>
    public string? Email { get; init; }

    /// <summary>A short English sentence. For a change to a user, each field that changed, from what to what.</summary>
    public string Details { get; init; } = string.Empty;

    public string? IpAddress { get; init; }
}

internal static class AuditDb
{
    public const string Trigger = "AuditEntries_InsertOnly";

    public static DbSet<AuditEntry> AuditEntries(this AppDbContext db) => db.Set<AuditEntry>();
}

internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> entry)
    {
        // The trigger tells EF not to read the new id back with OUTPUT, which SQL Server refuses
        // on a table with triggers.
        entry.ToTable("AuditEntries", table => table.HasTrigger(AuditDb.Trigger));
        entry.Property(e => e.Kind).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        entry.Property(e => e.Email).HasMaxLength(256);
        entry.Property(e => e.Details).HasMaxLength(1000);
        entry.Property(e => e.IpAddress).HasMaxLength(45).IsUnicode(false);
        entry.HasIndex(e => e.At);
        entry.HasIndex(e => e.ActorUserId);
        entry.HasIndex(e => e.SubjectUserId);
        // No foreign keys to the users: the log outlives a login that is deleted because its email
        // was never confirmed (M22), and its entries are never changed.
    }
}

/// <summary>
/// Writes audit entries. A change to a user and its entry are saved in one transaction, so a
/// change that fails leaves no entry and an entry never records a change that did not happen.
/// </summary>
public sealed class AuditLog(AppDbContext db, TimeProvider time, ICurrentUser currentUser, IHttpContextAccessor http)
{
    /// <summary>
    /// Runs <paramref name="change"/>, which may save several times through Identity, and saves the
    /// entry <paramref name="describe"/> gives, all in one transaction. Nothing is recorded, and
    /// nothing is kept, when the change fails or throws.
    /// </summary>
    public Task<IdentityResult> ChangeAsync(
        Func<Task<IdentityResult>> change, Func<AuditDraft?> describe, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var result = await change();
            if (!result.Succeeded)
            {
                return result;
            }

            if (describe() is { } draft)
            {
                Add(draft);
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return result;
        });

    /// <summary>Saves one entry on its own: for sign-ins, which change nothing else worth keeping with it.</summary>
    public async Task RecordAsync(AuditDraft draft, CancellationToken ct)
    {
        Add(draft);
        await db.SaveChangesAsync(ct);
    }

    private void Add(AuditDraft draft) => db.AuditEntries().Add(new AuditEntry
    {
        At = time.GetUtcNow(),
        Kind = draft.Kind,
        ActorUserId = draft.Anonymous ? null : draft.ActorUserId ?? currentUser.UserId,
        SubjectUserId = draft.SubjectUserId,
        Email = draft.Email,
        Details = draft.Details,
        IpAddress = http.HttpContext is { } context ? ClientAddress.ForRecord(context) : null,
    });
}

/// <summary>
/// An entry to write. The actor is the signed-in user unless <see cref="ActorUserId"/> names
/// someone, as for a sign-in, or <see cref="Anonymous"/> says nobody, as for a failed one.
/// </summary>
public sealed record AuditDraft(
    AuditKind Kind,
    int? SubjectUserId,
    string Details,
    int? ActorUserId = null,
    string? Email = null,
    bool Anonymous = false);

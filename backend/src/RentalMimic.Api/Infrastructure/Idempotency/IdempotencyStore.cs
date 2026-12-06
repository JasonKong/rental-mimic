using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Infrastructure.Idempotency;

/// <summary>What the store found when a request came in with a key.</summary>
public abstract record IdempotencyClaim
{
    /// <summary>The key is new: this request runs, and its record is the one with this id.</summary>
    public sealed record Claimed(int RecordId) : IdempotencyClaim;

    /// <summary>The same request was answered before: send that answer again.</summary>
    public sealed record Replay(int StatusCode, string? ContentType, string? Body) : IdempotencyClaim;

    /// <summary>The key was used for a different request.</summary>
    public sealed record Reused : IdempotencyClaim;

    /// <summary>The same request is still running.</summary>
    public sealed record InProgress : IdempotencyClaim;
}

/// <summary>Reads and writes <see cref="IdempotencyRecord"/>s. Each call saves at once.</summary>
public sealed class IdempotencyStore(AppDbContext db, TimeProvider time)
{
    /// <summary>How long a key and its response are kept.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// How long a key can stay in progress. A request that holds its key longer than this is taken to
    /// have died with the server, so its key can be claimed again rather than answer 409 for a day.
    /// </summary>
    public static readonly TimeSpan AbandonedAfter = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Claims the key for this request, or says why not. The unique index on (user, key) decides
    /// between two requests that arrive together: the second finds the first in progress.
    /// </summary>
    public async Task<IdempotencyClaim> ClaimAsync(int userId, string key, byte[] requestHash, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await db.IdempotencyRecords()
            .Where(r => r.UserId == userId && r.Key == key
                && (r.CreatedAt <= now - Lifetime || (r.StatusCode == 0 && r.CreatedAt <= now - AbandonedAfter)))
            .ExecuteDeleteAsync(ct);

        if (await FindAsync(userId, key, requestHash, ct) is { } earlier)
        {
            return earlier;
        }

        var record = new IdempotencyRecord { UserId = userId, Key = key, RequestHash = requestHash, CreatedAt = now };
        db.IdempotencyRecords().Add(record);
        try
        {
            await db.SaveChangesAsync(ct);
            return new IdempotencyClaim.Claimed(record.Id);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            db.Entry(record).State = EntityState.Detached;
            return await FindAsync(userId, key, requestHash, ct) ?? new IdempotencyClaim.InProgress();
        }
    }

    /// <summary>Keeps the response, so a repeat of the request gets it again.</summary>
    public Task CompleteAsync(int recordId, int statusCode, string? contentType, string body, CancellationToken ct) =>
        db.IdempotencyRecords()
            .Where(r => r.Id == recordId)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(r => r.StatusCode, statusCode)
                    .SetProperty(r => r.ContentType, contentType)
                    .SetProperty(r => r.ResponseBody, body),
                ct);

    /// <summary>Forgets the key, so the request can be sent again: it failed without an answer worth keeping.</summary>
    public Task ReleaseAsync(int recordId, CancellationToken ct) =>
        db.IdempotencyRecords().Where(r => r.Id == recordId).ExecuteDeleteAsync(ct);

    /// <summary>Removes the records older than <see cref="Lifetime"/>; returns how many.</summary>
    public Task<int> RemoveExpiredAsync(CancellationToken ct)
    {
        var cutoff = time.GetUtcNow() - Lifetime;
        return db.IdempotencyRecords().Where(r => r.CreatedAt <= cutoff).ExecuteDeleteAsync(ct);
    }

    private async Task<IdempotencyClaim?> FindAsync(int userId, string key, byte[] requestHash, CancellationToken ct)
    {
        var record = await db.IdempotencyRecords().AsNoTracking()
            .SingleOrDefaultAsync(r => r.UserId == userId && r.Key == key, ct);
        if (record is null)
        {
            return null;
        }

        if (!record.RequestHash.AsSpan().SequenceEqual(requestHash))
        {
            return new IdempotencyClaim.Reused();
        }

        return record.StatusCode == 0
            ? new IdempotencyClaim.InProgress()
            : new IdempotencyClaim.Replay(record.StatusCode, record.ContentType, record.ResponseBody);
    }
}

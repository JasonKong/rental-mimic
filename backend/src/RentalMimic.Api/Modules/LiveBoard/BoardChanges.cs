using System.Data.Common;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Transfers;

namespace RentalMimic.Api.Modules.LiveBoard;

/// <summary>
/// Tells the boards a unit of work changed (M10). It collects what changes as it is saved (orders
/// and their lines and units, bookings, transfers and their units, assets) and, once the change is
/// committed, works out the branches and sends each board <see cref="IBoardClient.BoardChanged"/>:
/// at once for a save outside an explicit transaction, at the commit for one inside it, and never
/// for a save that fails or a transaction that is rolled back or never committed. A change saved
/// around the change tracker, such as <c>ExecuteUpdate</c>, says what it changed with
/// <see cref="AssetsChangedAsync"/>. One per <see cref="AppDbContext"/>: a scoped service that is
/// also the context's interceptor.
/// </summary>
public sealed partial class BoardChanges(
    IServiceScopeFactory scopes,
    IHubContext<BoardHub, IBoardClient> hub,
    BoardWatchers watchers,
    ILogger<BoardChanges> logger) : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    private readonly Dictionary<Guid, Touched> _committing = [];
    private Touched? _saving;
    private Guid? _savingIn;

    /// <summary>
    /// The assets that bookings will change on, read before an <c>ExecuteUpdate</c> changes them;
    /// none when no board is open.
    /// </summary>
    public async Task<IReadOnlyCollection<int>> AssetsOfAsync(IQueryable<Booking> bookings, CancellationToken ct) =>
        watchers.Any ? await bookings.Select(b => b.AssetId).Distinct().ToListAsync(ct) : [];

    /// <summary>
    /// After a change to these assets' bookings that the change tracker did not see: tells their
    /// branches' boards when <paramref name="db"/>'s transaction commits, or now without one.
    /// </summary>
    public Task AssetsChangedAsync(AppDbContext db, IReadOnlyCollection<int> assetIds, CancellationToken ct)
    {
        if (assetIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        var touched = new Touched();
        touched.Assets.UnionWith(assetIds);
        if (db.Database.CurrentTransaction is { } transaction)
        {
            Committing(transaction.TransactionId).Add(touched);
            return Task.CompletedTask;
        }

        return TellAsync(touched, ct);
    }

    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Collect(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (Saved() is { } touched)
        {
            _ = TellAsync(touched, CancellationToken.None);
        }

        return result;
    }

    public async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (Saved() is { } touched)
        {
            await TellAsync(touched, cancellationToken);
        }

        return result;
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData) => _saving = null;

    public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _saving = null;
        return Task.CompletedTask;
    }

    public void SaveChangesCanceled(DbContextEventData eventData) => _saving = null;

    public Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        _saving = null;
        return Task.CompletedTask;
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (_committing.Remove(eventData.TransactionId, out var touched))
        {
            _ = TellAsync(touched, CancellationToken.None);
        }
    }

    public Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
        _committing.Remove(eventData.TransactionId, out var touched)
            ? TellAsync(touched, cancellationToken)
            : Task.CompletedTask;

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        _committing.Remove(eventData.TransactionId);

    public Task TransactionRolledBackAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        _committing.Remove(eventData.TransactionId);
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) =>
        _committing.Remove(eventData.TransactionId);

    public Task TransactionFailedAsync(
        DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _committing.Remove(eventData.TransactionId);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Notes what this save changes, and the explicit transaction it is part of, if any. A save
    /// outside one gets a transaction of EF's own, which starts after this and ends before
    /// <see cref="Saved"/>. With no board open there is nobody to tell, and nothing is noted.
    /// </summary>
    private void Collect(DbContext? context)
    {
        _saving = null;
        _savingIn = null;
        if (context is null || !watchers.Any)
        {
            return;
        }

        var touched = new Touched();
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            switch (entry.Entity)
            {
                case Order:
                    touched.Branches.UnionWith(Values(entry, nameof(Order.BranchId)));
                    break;
                case OrderLine line:
                    touched.Orders.Add(line.OrderId);
                    break;
                case OrderLineAsset unit:
                    touched.OrderLines.Add(unit.OrderLineId);
                    break;
                case Booking:
                    touched.Assets.UnionWith(Values(entry, nameof(Booking.AssetId)));
                    break;
                case Transfer:
                    touched.Branches.UnionWith(Values(entry, nameof(Transfer.FromBranchId)));
                    touched.Branches.UnionWith(Values(entry, nameof(Transfer.ToBranchId)));
                    break;
                case TransferAsset unit:
                    touched.Transfers.Add(unit.TransferId);
                    break;
                case Asset:
                    touched.Branches.UnionWith(Values(entry, nameof(Asset.BranchId)));
                    break;
            }
        }

        if (!touched.IsEmpty)
        {
            _saving = touched;
            _savingIn = context.Database.CurrentTransaction?.TransactionId;
        }
    }

    /// <summary>A save succeeded: what it changed, to tell now, or nothing when it waits for its transaction.</summary>
    private Touched? Saved()
    {
        var touched = _saving;
        _saving = null;
        if (touched is null || _savingIn is not { } transactionId)
        {
            return touched;
        }

        Committing(transactionId).Add(touched);
        return null;
    }

    private Touched Committing(Guid transactionId)
    {
        if (!_committing.TryGetValue(transactionId, out var touched))
        {
            touched = new Touched();
            _committing[transactionId] = touched;
        }

        return touched;
    }

    /// <summary>The value now and, for a changed row, the value it had: a moved asset changes both boards.</summary>
    private static IEnumerable<int> Values(EntityEntry entry, string property)
    {
        var value = entry.Property(property);
        yield return (int)value.CurrentValue!;
        if (entry.State == EntityState.Modified)
        {
            yield return (int)value.OriginalValue!;
        }
    }

    /// <summary>
    /// Works out the branches and tells their boards. The change is already committed, so nothing
    /// here may fail the request or make an execution strategy run it again: a failure is logged.
    /// </summary>
    private async Task TellAsync(Touched touched, CancellationToken ct)
    {
        if (!watchers.Any)
        {
            return;
        }

        try
        {
            foreach (var branchId in await BranchesAsync(touched, ct))
            {
                await hub.Clients.Group(BoardHub.GroupName(branchId)).BoardChanged(branchId);
            }
        }
        catch (Exception exception)
        {
            LogNotTold(exception);
        }
    }

    /// <summary>
    /// The branches whose boards changed, reading the rest from a context of its own: this one is
    /// in the middle of saving or committing. Rows added in the change have temporary keys here,
    /// which match nothing, but their parent order or transfer is in the change too.
    /// </summary>
    private async Task<IReadOnlyCollection<int>> BranchesAsync(Touched touched, CancellationToken ct)
    {
        var branches = new SortedSet<int>(touched.Branches);
        if (touched.Assets.Count + touched.Orders.Count + touched.OrderLines.Count + touched.Transfers.Count == 0)
        {
            return branches;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (touched.Assets.Count > 0)
        {
            int[] ids = [.. touched.Assets];
            branches.UnionWith(await db.Assets().Where(a => ids.Contains(a.Id)).Select(a => a.BranchId).ToListAsync(ct));
        }

        if (touched.Orders.Count > 0)
        {
            int[] ids = [.. touched.Orders];
            branches.UnionWith(await db.Orders().Where(o => ids.Contains(o.Id)).Select(o => o.BranchId).ToListAsync(ct));
        }

        if (touched.OrderLines.Count > 0)
        {
            int[] ids = [.. touched.OrderLines];
            branches.UnionWith(await (
                from l in db.OrderLines()
                join o in db.Orders() on l.OrderId equals o.Id
                where ids.Contains(l.Id)
                select o.BranchId).ToListAsync(ct));
        }

        if (touched.Transfers.Count > 0)
        {
            int[] ids = [.. touched.Transfers];
            foreach (var ends in await db.Transfers()
                .Where(t => ids.Contains(t.Id))
                .Select(t => new { t.FromBranchId, t.ToBranchId })
                .ToListAsync(ct))
            {
                branches.Add(ends.FromBranchId);
                branches.Add(ends.ToBranchId);
            }
        }

        return branches;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telling the boards about a change failed; they read themselves again within a minute.")]
    private partial void LogNotTold(Exception exception);

    /// <summary>What a unit of work changed, by the keys it knows.</summary>
    private sealed class Touched
    {
        public HashSet<int> Branches { get; } = [];

        public HashSet<int> Assets { get; } = [];

        public HashSet<int> Orders { get; } = [];

        public HashSet<int> OrderLines { get; } = [];

        public HashSet<int> Transfers { get; } = [];

        public bool IsEmpty =>
            Branches.Count + Assets.Count + Orders.Count + OrderLines.Count + Transfers.Count == 0;

        public void Add(Touched other)
        {
            Branches.UnionWith(other.Branches);
            Assets.UnionWith(other.Assets);
            Orders.UnionWith(other.Orders);
            OrderLines.UnionWith(other.OrderLines);
            Transfers.UnionWith(other.Transfers);
        }
    }
}

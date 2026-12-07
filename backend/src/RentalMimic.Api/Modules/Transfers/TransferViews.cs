using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Transfers;

/// <summary>One end of a transfer, as its rules and responses need it.</summary>
internal sealed record TransferBranchInfo(int Id, int RegionId, string Code, string Name, string TimeZoneId, bool IsActive)
{
    public BranchRef Ref => new(Id, RegionId);

    public TransferBranch ToResponse() => new(Id, Code, Name, TimeZoneId);
}

/// <summary>What the user may do to a transfer between two branches, from the design's M8 authorization table.</summary>
internal sealed record TransferPermissions(bool CanPlan, bool CanDispatch, bool CanReceive)
{
    public bool Allows(TransferAction action) => action switch
    {
        TransferAction.Dispatch => CanDispatch,
        TransferAction.Receive => CanReceive,
        TransferAction.Cancel => CanPlan,
        _ => false,
    };

    public static TransferPermissions For(UserScope? user, TransferBranchInfo from, TransferBranchInfo to) =>
        user is null
            ? new(false, false, false)
            : new(
                BranchScopeRules.CanManageBranch(user, from.Ref) && BranchScopeRules.CanManageBranch(user, to.Ref),
                BranchScopeRules.CanWorkAtBranch(user, from.Ref),
                BranchScopeRules.CanWorkAtBranch(user, to.Ref));

    public static string Forbidden(TransferAction action) => action switch
    {
        TransferAction.Dispatch => "You can dispatch transfers only from a branch where you work.",
        TransferAction.Receive => "You can receive transfers only at a branch where you work.",
        _ => "You can plan and cancel transfers only between branches you manage.",
    };
}

/// <summary>Loading transfers within the user's scope, and turning them into responses.</summary>
internal static class TransferViews
{
    public static Task<TransferBranchInfo?> BranchAsync(AppDbContext db, int branchId, CancellationToken ct) =>
        db.Set<Branch>().AsNoTracking()
            .Where(b => b.Id == branchId)
            .Select(b => new TransferBranchInfo(b.Id, b.RegionId, b.Code, b.Name, b.TimeZoneId, b.IsActive))
            .SingleOrDefaultAsync(ct);

    /// <summary>
    /// The transfer with its units, tracked unless <paramref name="tracked"/> is false, and its two
    /// branches; null when there is no such transfer or the user works at neither end, which the
    /// API answers alike with 404.
    /// </summary>
    public static async Task<(Transfer Transfer, TransferBranchInfo From, TransferBranchInfo To)?> LoadAsync(
        AppDbContext db, int id, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken ct, bool tracked = true)
    {
        var query = db.Transfers().Include(t => t.Assets);
        var transfer = await (tracked ? query : query.AsNoTracking()).SingleOrDefaultAsync(t => t.Id == id, ct);
        if (transfer is null)
        {
            return null;
        }

        var from = await BranchAsync(db, transfer.FromBranchId, ct) ?? throw new InvalidOperationException($"Transfer {id} has no source.");
        var to = await BranchAsync(db, transfer.ToBranchId, ct) ?? throw new InvalidOperationException($"Transfer {id} has no destination.");
        return await authorization.IsAllowedAsync(user, from.Ref, Policies.WorkAtBranch)
            || await authorization.IsAllowedAsync(user, to.Ref, Policies.WorkAtBranch)
            ? (transfer, from, to)
            : null;
    }

    /// <summary>The transfers a user may see: those with either end in their scope.</summary>
    public static IQueryable<Transfer> InScope(AppDbContext db, ClaimsPrincipal principal)
    {
        var user = UserScope.From(principal);
        var transfers = db.Transfers().AsNoTracking();
        return user?.Role switch
        {
            UserRole.Admin => transfers,
            UserRole.RegionManager when user.RegionId is { } region => transfers.Where(t =>
                db.Set<Branch>().Any(b => (b.Id == t.FromBranchId || b.Id == t.ToBranchId) && b.RegionId == region)),
            UserRole.Staff when user.HomeBranchId is { } home => transfers.Where(t => t.FromBranchId == home || t.ToBranchId == home),
            _ => transfers.Where(t => false),
        };
    }

    public static async Task<TransferResponse> ToResponseAsync(
        AppDbContext db,
        Transfer transfer,
        TransferBranchInfo from,
        TransferBranchInfo to,
        TransferPermissions permissions,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var ids = transfer.Assets.Select(a => a.AssetId).ToList();
        var units = await db.Assets().AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .OrderBy(a => a.AssetTag)
            .Select(a => new TransferUnit(a.Id, a.AssetTag, a.ProductId, a.Product.Sku, a.Product.Name, a.Status))
            .ToListAsync(ct);
        var people = new[] { transfer.DispatchedBy, transfer.ReceivedBy, transfer.CancelledBy }.OfType<int>().Distinct().ToList();
        var names = await db.Users.AsNoTracking()
            .Where(u => people.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        TransferPerson? Person(int? id) => id is { } value ? new TransferPerson(value, names[value]) : null;
        DateTimeOffset? At(DateTimeOffset? instant, TransferBranchInfo branch) =>
            instant is { } value ? BranchTime.AtBranch(value, branch.TimeZoneId) : null;

        var allowed = TransferStateMachine.AllowedActions(transfer.Status, BranchRules.LocalDate(now, from.TimeZoneId), transfer.DispatchDate)
            .Where(permissions.Allows)
            .ToList();
        return new TransferResponse(
            transfer.Id,
            transfer.Number,
            transfer.Status,
            from.ToResponse(),
            to.ToResponse(),
            BranchTime.AtBranch(transfer.DispatchAt, from.TimeZoneId),
            BranchTime.AtBranch(transfer.ArriveAt, to.TimeZoneId),
            At(transfer.DispatchedAt, from),
            Person(transfer.DispatchedBy),
            At(transfer.ReceivedAt, to),
            Person(transfer.ReceivedBy),
            At(transfer.CancelledAt, from),
            Person(transfer.CancelledBy),
            transfer.CancelReason,
            transfer.Note,
            units,
            allowed,
            ETags.ToVersion(transfer.RowVersion));
    }
}

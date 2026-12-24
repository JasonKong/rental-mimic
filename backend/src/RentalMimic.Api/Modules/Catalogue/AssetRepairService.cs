using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>An asset to send for repair, and why; <c>OrderId</c> is the order whose check-in found the damage.</summary>
public sealed record AssetRepair(int AssetId, string Reason, int? OrderId = null);

/// <summary>The catalogue's interface for other modules that find an asset damaged, as check-in does (M5).</summary>
public interface IAssetRepairs
{
    /// <summary>
    /// Moves each asset that is in service to <see cref="AssetStatus.UnderRepair"/>, opens its
    /// repair (M20) and records the change with its reason, inside the caller's transaction. An
    /// asset already under repair or retired stays as it is. A reason longer than the catalogue
    /// keeps is shortened.
    /// </summary>
    Task SendForRepairAsync(IReadOnlyCollection<AssetRepair> repairs, CancellationToken ct);
}

internal sealed class AssetRepairService(AppDbContext db, TimeProvider time, ICurrentUser currentUser, IAvailabilityService availability) : IAssetRepairs
{
    public async Task SendForRepairAsync(IReadOnlyCollection<AssetRepair> repairs, CancellationToken ct)
    {
        if (repairs.Count == 0)
        {
            return;
        }

        var ids = repairs.Select(r => r.AssetId).Distinct().ToList();
        var assets = await db.Assets()
            .Where(a => ids.Contains(a.Id) && a.Status == AssetStatus.InService)
            .ToDictionaryAsync(a => a.Id, ct);
        var now = time.GetUtcNow();
        var userId = currentUser.UserId ?? throw new InvalidOperationException("A status change needs a signed-in user.");
        // A unit with a repair already booked starts it now, for the damage as well (M22).
        var scheduled = await db.Repairs()
            .Where(r => ids.Contains(r.AssetId) && r.Status == RepairStatus.Scheduled)
            .ToDictionaryAsync(r => r.AssetId, ct);
        foreach (var repair in repairs.DistinctBy(r => r.AssetId))
        {
            if (!assets.TryGetValue(repair.AssetId, out var asset))
            {
                continue;
            }

            db.AssetStatusChanges().Add(new AssetStatusChange
            {
                AssetId = asset.Id,
                FromStatus = asset.Status,
                ToStatus = AssetStatus.UnderRepair,
                Reason = Shorten(repair.Reason.Trim(), AssetStatusChangeConfiguration.MaxReasonLength),
                At = now,
                By = userId,
            });
            if (scheduled.TryGetValue(asset.Id, out var booked))
            {
                booked.OrderId = repair.OrderId;
                booked.Description = Shorten($"{repair.Reason.Trim()}. Booked: {booked.Description}", RepairConfiguration.MaxTextLength);
                booked.Status = RepairStatus.Open;
                booked.OpenedAt = now;
                booked.OpenedBy = userId;
                await availability.ReleaseAsync(booked.BlockGroupId!.Value, ct);
            }
            else
            {
                db.Repairs().Add(new Repair
                {
                    AssetId = asset.Id,
                    OrderId = repair.OrderId,
                    Description = Shorten(repair.Reason.Trim(), RepairConfiguration.MaxTextLength),
                    OpenedAt = now,
                    OpenedBy = userId,
                    Status = RepairStatus.Open,
                });
            }

            asset.Status = AssetStatus.UnderRepair;
        }

        await db.SaveChangesAsync(ct);
    }

    internal static string Shorten(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max - 1), "…");
}

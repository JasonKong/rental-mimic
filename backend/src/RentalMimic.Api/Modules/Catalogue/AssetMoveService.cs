using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>The catalogue's interface for moving assets to another branch, which only a transfer's receipt does (M8).</summary>
public interface IAssetMoves
{
    /// <summary>Moves each asset to <paramref name="branchId"/>, keeping its status, inside the caller's transaction.</summary>
    Task MoveAsync(IReadOnlyCollection<int> assetIds, int branchId, CancellationToken ct);
}

internal sealed class AssetMoveService(AppDbContext db) : IAssetMoves
{
    public async Task MoveAsync(IReadOnlyCollection<int> assetIds, int branchId, CancellationToken ct)
    {
        if (assetIds.Count == 0)
        {
            return;
        }

        var ids = assetIds.Distinct().ToList();
        var assets = await db.Assets().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        if (assets.Count != ids.Count)
        {
            throw new InvalidOperationException("Every asset to move must exist.");
        }

        foreach (var asset in assets)
        {
            asset.BranchId = branchId;
        }

        await db.SaveChangesAsync(ct);
    }
}

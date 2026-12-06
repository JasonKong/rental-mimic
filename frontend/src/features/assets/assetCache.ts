import type { QueryClient } from '@tanstack/react-query';
import {
  getGetAssetQueryKey,
  getGetProductStockQueryKey,
  getListAssetStatusChangesQueryKey,
  getListAssetsQueryKey,
  getListProductsQueryKey,
} from '../../api/endpoints/catalogue/catalogue';
import type { AssetResponse } from '../../api/model';

/**
 * After an asset is created or changed: asset lists, the asset itself, its history, its
 * product's stock, and product lists (which count units that are not retired).
 */
export function refreshAsset(queryClient: QueryClient, asset: AssetResponse): Promise<unknown> {
  queryClient.setQueryData(getGetAssetQueryKey(asset.id), asset);
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListAssetsQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getListAssetStatusChangesQueryKey(asset.id) }),
    queryClient.invalidateQueries({ queryKey: getGetProductStockQueryKey(asset.productId) }),
    queryClient.invalidateQueries({ queryKey: getListProductsQueryKey() }),
  ]);
}

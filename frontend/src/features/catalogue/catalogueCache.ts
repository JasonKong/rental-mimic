import type { QueryClient } from '@tanstack/react-query';
import {
  getGetProductQueryKey,
  getListCategoriesQueryKey,
  getListProductsQueryKey,
} from '../../api/endpoints/catalogue/catalogue';

/** After categories change: the tree, and product lists that show category names. */
export function invalidateCategories(queryClient: QueryClient): Promise<unknown> {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListCategoriesQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getListProductsQueryKey() }),
  ]);
}

/** After a product is created or changed: product lists, and the tree's product counts. */
export function invalidateProducts(queryClient: QueryClient, productId?: number): Promise<unknown> {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListProductsQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getListCategoriesQueryKey() }),
    ...(productId === undefined
      ? []
      : [queryClient.invalidateQueries({ queryKey: getGetProductQueryKey(productId) })]),
  ]);
}

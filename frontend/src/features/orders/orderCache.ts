import type { QueryClient } from '@tanstack/react-query';
import {
  getGetBranchBoardQueryKey,
  getGetOrderQueryKey,
  getListOrderEventsQueryKey,
  getListOrdersQueryKey,
} from '../../api/endpoints/orders/orders';
import type { OrderResponse } from '../../api/model';
import { invalidateAvailability } from '../availability/availabilityCache';

/**
 * After an order is created or changed: the order itself, its events, order lists, its branch's
 * board, and availability, since an action may take, release or end bookings.
 */
export function refreshOrder(queryClient: QueryClient, order: OrderResponse): Promise<unknown> {
  queryClient.setQueryData(getGetOrderQueryKey(order.id), order);
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListOrderEventsQueryKey(order.id) }),
    queryClient.invalidateQueries({ queryKey: getListOrdersQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getGetBranchBoardQueryKey(order.branch.id) }),
    invalidateAvailability(queryClient),
  ]);
}

/** A fresh key for one attempt at an action, so a repeat of the same request is safe. */
export function newIdempotencyKey(): string {
  return crypto.randomUUID();
}

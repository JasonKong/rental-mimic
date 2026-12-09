import type { QueryClient } from '@tanstack/react-query';
import {
  getGetBranchBoardQueryKey,
  getGetOrderQueryKey,
  getGetOrderSettlementQueryKey,
  getListOrderEventsQueryKey,
  getListOrdersQueryKey,
} from '../../api/endpoints/orders/orders';
import type { OrderResponse, SettlementResponse } from '../../api/model';
import { invalidateAvailability } from '../availability/availabilityCache';

/**
 * After an order is created or changed: the order itself, its events, order lists, its branch's
 * board, and availability, since an action may take, release or end bookings.
 */
export function refreshOrder(queryClient: QueryClient, order: OrderResponse): Promise<unknown> {
  queryClient.setQueryData(getGetOrderQueryKey(order.id), order);
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListOrderEventsQueryKey(order.id) }),
    queryClient.invalidateQueries({ queryKey: getGetOrderSettlementQueryKey(order.id) }),
    queryClient.invalidateQueries({ queryKey: getListOrdersQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getGetBranchBoardQueryKey(order.branch.id) }),
    invalidateAvailability(queryClient),
  ]);
}

/**
 * After a charge, a payment or a refund: the settlement as the API answered, and the order read
 * again, since the change gave it a new version, with its events and the lists that show it.
 */
export function refreshSettlement(
  queryClient: QueryClient,
  orderId: number,
  settlement: SettlementResponse,
): Promise<unknown> {
  queryClient.setQueryData(getGetOrderSettlementQueryKey(orderId), settlement);
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getGetOrderQueryKey(orderId) }),
    queryClient.invalidateQueries({ queryKey: getListOrderEventsQueryKey(orderId) }),
    queryClient.invalidateQueries({ queryKey: getListOrdersQueryKey() }),
  ]);
}

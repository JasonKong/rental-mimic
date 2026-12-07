import { OrderSource, OrderStatus, type ReturnCondition } from '../../api/model';

export const orderStatusLabels: Record<OrderStatus, string> = {
  Quote: 'Quote',
  Reserved: 'Reserved',
  OnRent: 'On rent',
  Returned: 'Returned',
  Closed: 'Closed',
  Cancelled: 'Cancelled',
};

export const orderStatusColors: Record<OrderStatus, string | undefined> = {
  Quote: 'blue',
  Reserved: 'purple',
  OnRent: 'green',
  Returned: 'cyan',
  Closed: undefined,
  Cancelled: 'red',
};

export const orderStatusOptions = Object.values(OrderStatus).map((status) => ({
  value: status,
  label: orderStatusLabels[status],
}));

/** Where an order was placed (M13): by staff here, or by the customer on the storefront. */
export const orderSourceLabels: Record<OrderSource, string> = {
  BackOffice: 'By staff',
  Online: 'Online',
};

export const orderSourceOptions = Object.values(OrderSource).map((source) => ({
  value: source,
  label: orderSourceLabels[source],
}));

export const returnConditionLabels: Record<NonNullable<ReturnCondition>, string> = {
  Good: 'Good',
  Damaged: 'Damaged',
};

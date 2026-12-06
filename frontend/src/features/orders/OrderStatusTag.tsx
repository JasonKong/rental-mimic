import { Tag } from 'antd';
import type { OrderSummary } from '../../api/model';
import { isOverdue } from './orderFormat';
import { orderStatusColors, orderStatusLabels } from './orderStatus';

/** The order's status, and whether it is overdue. */
export function OrderStatusTag({ order }: { order: Pick<OrderSummary, 'status' | 'returnAt'> }) {
  return (
    <span>
      <Tag color={orderStatusColors[order.status]}>{orderStatusLabels[order.status]}</Tag>
      {isOverdue(order) && <Tag color="red">Overdue</Tag>}
    </span>
  );
}

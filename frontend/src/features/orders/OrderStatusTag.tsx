import { Tag } from 'antd';
import type { OrderSource, OrderSummary } from '../../api/model';
import { isOverdue } from './orderFormat';
import { orderStatusColors, orderStatusLabels } from './orderStatus';

/** The order's status, whether it is overdue, and whether the customer placed it online (M13). */
export function OrderStatusTag({
  order,
}: {
  order: Pick<OrderSummary, 'status' | 'returnAt'> & { source?: OrderSource };
}) {
  return (
    <span>
      <Tag color={orderStatusColors[order.status]}>{orderStatusLabels[order.status]}</Tag>
      {isOverdue(order) && <Tag color="red">Overdue</Tag>}
      {order.source === 'Online' && <Tag color="geekblue">Online</Tag>}
    </span>
  );
}

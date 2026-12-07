import { Alert, Skeleton, Timeline, Typography } from 'antd';
import { useListOrderEvents } from '../../api/endpoints/orders/orders';
import { describeError } from '../../app/errors';
import {
  describeEventData,
  formatOrderTime,
  orderEventColors,
  orderEventLabels,
} from './orderFormat';

/**
 * The order's story from its events, oldest first: what happened, when, by whom, and what it
 * recorded. A customer's storefront login shows as "Online customer" with its name (M13).
 */
export function OrderTimeline({ orderId }: { orderId: number }) {
  const events = useListOrderEvents(orderId, { query: { meta: { handlesErrors: true } } });

  if (events.isPending) {
    return <Skeleton active paragraph={{ rows: 2 }} />;
  }

  if (events.isError) {
    return <Alert type="error" showIcon title={describeError(events.error).title} />;
  }

  return (
    <Timeline
      items={events.data.map((event) => ({
        key: event.id,
        color: orderEventColors[event.type],
        title: formatOrderTime(event.at),
        content: (
          <>
            <Typography.Text strong>{orderEventLabels[event.type]}</Typography.Text>{' '}
            <Typography.Text type="secondary">
              by {event.byCustomer ? `Online customer (${event.byName})` : event.byName}
            </Typography.Text>
            {describeEventData(event.data).map((line) => (
              <div key={line}>{line}</div>
            ))}
          </>
        ),
      }))}
    />
  );
}

import type { ReactNode } from 'react';
import { Card, Descriptions, Flex, Skeleton, Tag, Typography } from 'antd';
import { Link, useParams } from 'react-router';
import { useGetOrder } from '../../api/endpoints/orders/orders';
import type { OrderResponse } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { formatCalendarDate, formatPercent } from '../../app/format';
import { readId } from '../../app/listParams';
import { todayAt } from '../availability/availabilityParams';
import { PricedLinesTable, PriceTotals } from '../quotes/PriceTables';
import { OrderActions } from './OrderActions';
import { formatOrderTime } from './orderFormat';
import { OrderStatusTag } from './OrderStatusTag';
import { OrderTimeline } from './OrderTimeline';
import { OrderUnitsTable } from './OrderUnitsTable';

/** One order: what it is, its price and its working, its units, its story, and what can happen next. */
export function OrderPage() {
  const id = readId(useParams().id ?? null);
  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <Order key={id} id={id} />;
}

function Order({ id }: { id: number }) {
  const order = useGetOrder(id, { query: { meta: { handlesErrors: true } } });

  if (order.isPending) {
    return <Skeleton active />;
  }

  if (order.isError) {
    return <ErrorResult error={order.error} />;
  }

  const data = order.data;
  return (
    <Card>
      <Link to="/orders">All orders</Link>
      <Flex justify="space-between" align="center" wrap gap="middle">
        <Flex align="center" gap="small">
          <Typography.Title level={3}>Order {data.number}</Typography.Title>
          <OrderStatusTag order={data} />
        </Flex>
        <OrderActions order={data} />
      </Flex>
      <OrderHeader order={data} />
      <Section title="Lines">
        <PricedLinesTable
          lines={data.lines.map((line) => ({ ...line, minimumCharge: line.rates.minimumCharge }))}
        />
      </Section>
      <Section title="Units">
        {data.status === 'Cancelled' && data.lines.some((line) => line.assets.length > 0) && (
          <Typography.Paragraph type="secondary">
            These units were released when the order was cancelled.
          </Typography.Paragraph>
        )}
        <OrderUnitsTable order={data} />
      </Section>
      <Section title="Totals">
        <Flex vertical>
          <PriceTotals totals={data} />
        </Flex>
      </Section>
      <Section title="History">
        <OrderTimeline orderId={data.id} />
      </Section>
    </Card>
  );
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section aria-label={title} style={{ marginTop: 24 }}>
      <Typography.Title level={4}>{title}</Typography.Title>
      {children}
    </section>
  );
}

function OrderHeader({ order }: { order: OrderResponse }) {
  const today = todayAt(order.branch.timeZoneId);
  const expired = order.status === 'Quote' && order.quoteValidUntil < today;
  return (
    <Descriptions
      size="small"
      column={{ xs: 1, md: 2 }}
      items={[
        {
          key: 'customer',
          label: 'Customer',
          children: (
            <>
              <Link to={`/customers/${order.customer.id}`}>
                {order.customer.code} {order.customer.name}
              </Link>
              {order.discountPercent > 0 && `, ${formatPercent(order.discountPercent)} discount`}
            </>
          ),
        },
        {
          key: 'branch',
          label: 'Branch',
          children: `${order.branch.code} ${order.branch.name}`,
        },
        { key: 'pickup', label: 'Pickup', children: formatOrderTime(order.pickupAt) },
        { key: 'return', label: 'Return', children: formatOrderTime(order.returnAt) },
        ...(order.actualPickupAt === null
          ? []
          : [
              {
                key: 'pickedUp',
                label: 'Actual pickup',
                children: formatOrderTime(order.actualPickupAt),
              },
            ]),
        ...(order.actualReturnAt === null
          ? []
          : [
              {
                key: 'returned',
                label: 'Actual return',
                children: formatOrderTime(order.actualReturnAt),
              },
            ]),
        ...(order.status === 'Quote'
          ? [
              {
                key: 'validUntil',
                label: 'Quote valid until',
                children: (
                  <>
                    {formatCalendarDate(order.quoteValidUntil)}
                    {expired && (
                      <Tag color="orange" style={{ marginLeft: 8 }}>
                        Expired: edit it to price it again
                      </Tag>
                    )}
                  </>
                ),
              },
            ]
          : []),
        {
          key: 'priceList',
          label: 'Price list',
          children: `${order.priceList.name}, from ${formatCalendarDate(order.priceList.validFrom)}`,
        },
        { key: 'created', label: 'Created', children: formatOrderTime(order.createdAt) },
        ...(order.notes === null
          ? []
          : [{ key: 'notes', label: 'Notes', children: order.notes, span: 'filled' as const }]),
      ]}
    />
  );
}

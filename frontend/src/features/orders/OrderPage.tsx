import type { ReactNode } from 'react';
import { Card, Descriptions, Flex, Skeleton, Tag, Typography } from 'antd';
import { Link, useLocation, useNavigate, useParams } from 'react-router';
import { useGetOrder, useListOrderRepairs } from '../../api/endpoints/orders/orders';
import type { OrderResponse } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { formatCalendarDate, formatPercent } from '../../app/format';
import { readId } from '../../app/listParams';
import { todayAt } from '../availability/availabilityParams';
import { PricedLinesTable, PriceTotals } from '../quotes/PriceTables';
import { CheckInDialog } from './CheckInDialog';
import { CheckOutDialog } from './CheckOutDialog';
import { OrderActions, type OrderDialog } from './OrderActions';
import { OrderDeposit } from './OrderDeposit';
import { OrderReminders } from './OrderReminders';
import { OrderRepairs } from './OrderRepairs';
import { OrderSettlement } from './OrderSettlement';
import { OrderLinePartsTable } from './OrderLinePartsTable';
import { formatOrderTime } from './orderFormat';
import { OrderStatusTag } from './OrderStatusTag';
import { OrderTimeline } from './OrderTimeline';
import { OrderUnitsTable } from './OrderUnitsTable';

/**
 * One order: what it is, its price and its working, its units, an online order's deposit (M14),
 * its story, and what can happen next. At /orders/:id/check-out and /check-in the page has that dialog open, when the order
 * allows it.
 */
export function OrderPage({ dialog }: { dialog?: OrderDialog }) {
  const id = readId(useParams().id ?? null);
  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <Order key={id} id={id} dialog={dialog} />;
}

function Order({ id, dialog }: { id: number; dialog?: OrderDialog }) {
  const order = useGetOrder(id, { query: { meta: { handlesErrors: true } } });
  const navigate = useNavigate();
  const opened = useLocation().state as { fromOrder?: boolean } | null;
  // Back to the order: through history when the page opened the dialog, so Back does not reopen it.
  const closeDialog = () =>
    void (opened?.fromOrder ? navigate(-1) : navigate(`/orders/${id}`, { replace: true }));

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
      {data.lines.some((line) => line.parts.length > 1) && (
        <Section title="Priced in parts">
          <Typography.Paragraph type="secondary">
            Units that came back at different times are priced for their own periods; units still
            out are priced to the planned return, or to now once that has passed.
            {data.status === 'OnRent' && ' The total is provisional until the last unit is back.'}
          </Typography.Paragraph>
          <OrderLinePartsTable order={data} />
        </Section>
      )}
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
      {data.source === 'Online' && (
        <Section title="Deposit">
          <OrderDeposit orderId={data.id} />
        </Section>
      )}
      {['Reserved', 'OnRent', 'Returned', 'Closed'].includes(data.status) && (
        <Section title="Reminders">
          <OrderReminders orderId={data.id} />
        </Section>
      )}
      {['Returned', 'Closed'].includes(data.status) && <OrderRepairsSection orderId={data.id} />}
      {['OnRent', 'Returned', 'Closed'].includes(data.status) && (
        <Section title="Settlement">
          <OrderSettlement order={data} />
        </Section>
      )}
      <Section title="History">
        <OrderTimeline orderId={data.id} />
      </Section>
      {dialog === 'CheckOut' && data.allowedActions.includes('CheckOut') && (
        <CheckOutDialog order={data} onClose={closeDialog} />
      )}
      {dialog === 'CheckIn' && data.allowedActions.includes('CheckIn') && (
        <CheckInDialog order={data} onClose={closeDialog} />
      )}
    </Card>
  );
}

/** The repairs the order's check-in opened (M20); the section is left out when it opened none. */
function OrderRepairsSection({ orderId }: { orderId: number }) {
  const repairs = useListOrderRepairs(orderId, { query: { meta: { handlesErrors: true } } });
  if (!repairs.data || repairs.data.length === 0) {
    return null;
  }

  return (
    <Section title="Repairs">
      <OrderRepairs repairs={repairs.data} />
    </Section>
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

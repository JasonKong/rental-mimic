import { useQueryClient } from '@tanstack/react-query';
import {
  Alert,
  App,
  Button,
  Descriptions,
  Flex,
  Popconfirm,
  Skeleton,
  Space,
  Table,
  Tag,
  Typography,
} from 'antd';
import { useState } from 'react';
import { Link } from 'react-router';
import { useGetOrderSettlement, useRemoveOrderCharge } from '../../api/endpoints/orders/orders';
import type {
  OrderResponse,
  SettlementCharge,
  SettlementPayment,
  SettlementResponse,
} from '../../api/model';
import { reportError } from '../../app/errorBus';
import { describeError } from '../../app/errors';
import { ApiError } from '../../app/http';
import { formatMoney } from '../quotes/quoteFormat';
import { refreshSettlement } from './orderCache';
import { formatOrderTime } from './orderFormat';
import { CardReturnDialog, ChargeDialog, PaymentDialog } from './settlementDialogs';
import {
  balanceSide,
  chargeTypeLabels,
  paymentKindLabels,
  paymentMethodLabels,
  unsignedAmount,
} from './settlementFormat';

const depositStatusNames = {
  Pending: 'not paid yet',
  Paid: 'paid',
  Expired: 'not paid in time',
  Refunding: 'being refunded',
  Refunded: 'refunded',
  RefundFailed: 'refund failed',
} as const;

type Dialog = 'charge' | 'payment' | 'refund' | 'card' | null;

/**
 * An order's money (M16): the hire's total, its charges, the deposit, what was taken and given
 * back at the branch, and the balance. Staff add charges to a returned order, take payments and
 * give refunds; the API calculates every amount and refuses what is not allowed. A closed order
 * links to its invoice, and takes or gives back money a credit or debit note left unsettled. What
 * the branch owes can also go back to the card an online deposit was paid with (M22).
 */
export function OrderSettlement({ order }: { order: OrderResponse }) {
  const settlement = useGetOrderSettlement(order.id, { query: { meta: { handlesErrors: true } } });
  const [dialog, setDialog] = useState<Dialog>(null);

  if (settlement.isPending) {
    return <Skeleton active paragraph={{ rows: 3 }} />;
  }

  if (settlement.isError) {
    return <Alert type="error" showIcon title={describeError(settlement.error).title} />;
  }

  const data = settlement.data;
  const side = balanceSide(data);
  const open = order.status === 'OnRent' || order.status === 'Returned';
  const owedAfterClosing = order.status === 'Closed' && data.invoiceNumber !== null;
  const returnable = Number(data.deposit?.returnable.amount ?? 0) > 0;
  const close = () => setDialog(null);
  return (
    <>
      <Descriptions
        size="small"
        column={{ xs: 1, md: 2 }}
        items={[
          { key: 'hire', label: 'Hire total', children: formatMoney(data.orderTotal) },
          { key: 'charges', label: 'Charges', children: formatMoney(data.chargesTotal) },
          ...(Number(data.debited.amount) === 0
            ? []
            : [{ key: 'debited', label: 'Added later', children: formatMoney(data.debited) }]),
          ...(Number(data.credited.amount) === 0
            ? []
            : [{ key: 'credited', label: 'Credited', children: formatMoney(data.credited) }]),
          ...(Number(data.writtenOff.amount) === 0
            ? []
            : [
                { key: 'writtenOff', label: 'Written off', children: formatMoney(data.writtenOff) },
              ]),
          ...(data.deposit === null
            ? []
            : [
                {
                  key: 'deposit',
                  label: 'Deposit',
                  children:
                    data.deposit.status === 'Paid'
                      ? `${formatMoney(data.deposit.amount)}, paid${
                          Number(data.deposit.returnedToCard.amount) === 0
                            ? ''
                            : `, ${formatMoney(data.deposit.returnedToCard)} returned to the card`
                        }`
                      : `${formatMoney(data.deposit.amount)}, ${depositStatusNames[data.deposit.status]}: it does not count`,
                },
              ]),
          { key: 'taken', label: 'Taken at the branch', children: formatMoney(data.taken) },
          {
            key: 'given',
            label: 'Given back at the branch',
            children: formatMoney(data.givenBack),
          },
          {
            key: 'balance',
            label: 'Balance',
            children: (
              <Typography.Text strong>
                {side === 'settled' && 'Settled'}
                {side === 'owed' && `The customer owes ${formatMoney(data.balance)}`}
                {side === 'refundable' &&
                  `The branch owes the customer ${formatMoney({
                    amount: unsignedAmount(data.balance.amount),
                    currency: data.balance.currency,
                  })}`}
              </Typography.Text>
            ),
            span: 'filled',
          },
          ...(data.invoiceNumber === null
            ? []
            : [
                {
                  key: 'invoice',
                  label: 'Invoice',
                  children: <Link to={`/orders/${order.id}/invoice`}>{data.invoiceNumber}</Link>,
                  span: 'filled' as const,
                },
              ]),
        ]}
      />
      {order.status === 'Closed' && data.invoiceNumber === null && (
        <Typography.Paragraph type="secondary">
          This order was closed before invoices began, so it has none.
        </Typography.Paragraph>
      )}
      {(open || side === 'refundable' || (owedAfterClosing && side === 'owed')) && (
        <Space wrap style={{ marginTop: 12 }}>
          {order.status === 'Returned' && (
            <Button onClick={() => setDialog('charge')}>Add charge</Button>
          )}
          {(open || owedAfterClosing) && side === 'owed' && (
            <Button onClick={() => setDialog('payment')}>Take payment</Button>
          )}
          {side === 'refundable' && (
            <Button onClick={() => setDialog('refund')}>Give refund</Button>
          )}
          {returnable && <Button onClick={() => setDialog('card')}>Return to card</Button>}
        </Space>
      )}
      {data.charges.length > 0 && <ChargesTable order={order} settlement={data} />}
      {data.payments.length > 0 && <PaymentsTable payments={data.payments} />}
      {dialog === 'charge' && <ChargeDialog order={order} settlement={data} onClose={close} />}
      {dialog === 'payment' && (
        <PaymentDialog order={order} settlement={data} kind="Payment" onClose={close} />
      )}
      {dialog === 'card' && <CardReturnDialog order={order} settlement={data} onClose={close} />}
      {dialog === 'refund' && (
        <PaymentDialog order={order} settlement={data} kind="Refund" onClose={close} />
      )}
    </>
  );
}

function ChargesTable({
  order,
  settlement,
}: {
  order: OrderResponse;
  settlement: SettlementResponse;
}) {
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const remove = useRemoveOrderCharge({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void refreshSettlement(queryClient, order.id, saved);
        notification.success({ title: 'Charge removed.' });
      },
      onError: (error) => {
        void queryClient.invalidateQueries();
        if (error instanceof ApiError && error.code === 'STALE_VERSION') {
          notification.warning({
            title: 'Someone else changed this order.',
            description: 'The page now shows their version. Check it and try again.',
          });
          return;
        }

        reportError(error);
      },
    },
  });
  return (
    <Flex vertical style={{ marginTop: 16 }}>
      <Typography.Title level={5}>Charges</Typography.Title>
      <Table<SettlementCharge>
        size="small"
        pagination={false}
        rowKey="id"
        dataSource={settlement.charges}
        columns={[
          {
            title: 'Type',
            dataIndex: 'type',
            render: (type: SettlementCharge['type']) => chargeTypeLabels[type],
          },
          {
            title: 'What it is for',
            render: (_, charge) => (
              <>
                {charge.description}
                {charge.assetTag !== null && <Tag style={{ marginLeft: 8 }}>{charge.assetTag}</Tag>}
              </>
            ),
          },
          { title: 'Before tax', align: 'right', render: (_, c) => c.net.amount },
          { title: 'Tax', align: 'right', render: (_, c) => c.tax.amount },
          { title: 'Total', align: 'right', render: (_, c) => c.total.amount },
          ...(order.status === 'Returned'
            ? [
                {
                  title: '',
                  key: 'remove',
                  render: (_: unknown, charge: SettlementCharge) => (
                    <Popconfirm
                      title="Remove this charge?"
                      okText="Remove"
                      cancelText="Keep it"
                      onConfirm={() =>
                        remove.mutate({
                          id: order.id,
                          chargeId: charge.id,
                          headers: { 'If-Match': `"${settlement.version}"` },
                        })
                      }
                    >
                      <Button size="small" danger loading={remove.isPending}>
                        Remove
                      </Button>
                    </Popconfirm>
                  ),
                },
              ]
            : []),
        ]}
      />
    </Flex>
  );
}

function PaymentsTable({ payments }: { payments: SettlementPayment[] }) {
  return (
    <Flex vertical style={{ marginTop: 16 }}>
      <Typography.Title level={5}>Taken and given back at the branch</Typography.Title>
      <Table<SettlementPayment>
        size="small"
        pagination={false}
        rowKey="id"
        dataSource={payments}
        columns={[
          { title: 'When', render: (_, p) => formatOrderTime(p.at) },
          { title: 'What', render: (_, p) => paymentKindLabels[p.kind] },
          { title: 'How', render: (_, p) => paymentMethodLabels[p.method] },
          { title: 'Amount', align: 'right', render: (_, p) => formatMoney(p.amount) },
          { title: 'Reference', dataIndex: 'reference', render: (r: string | null) => r ?? '' },
          { title: 'By', dataIndex: 'takenBy' },
        ]}
      />
    </Flex>
  );
}

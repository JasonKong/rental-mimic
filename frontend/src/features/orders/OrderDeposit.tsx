import { Alert, Descriptions, Skeleton, Tag, Typography } from 'antd';
import { useGetOrderDeposit } from '../../api/endpoints/orders/orders';
import type { OrderDepositResponse, PaymentProvider, PaymentStatus } from '../../api/model';
import { describeError } from '../../app/errors';
import { ApiError } from '../../app/http';
import { formatMoney } from '../quotes/quoteFormat';
import { formatOrderTime } from './orderFormat';

const depositStatusLabels: Record<PaymentStatus, string> = {
  Pending: 'Waiting to be paid',
  Paid: 'Paid',
  Expired: 'Not paid in time',
  Refunding: 'Being refunded',
  Refunded: 'Refunded',
  RefundFailed: 'Refund failed',
};

const depositStatusColors: Record<PaymentStatus, string> = {
  Pending: 'gold',
  Paid: 'green',
  Expired: 'default',
  Refunding: 'blue',
  Refunded: 'default',
  RefundFailed: 'red',
};

const providerLabels: Record<PaymentProvider, string> = {
  Fake: 'Test provider: no money moves',
  Stripe: 'Stripe, in test mode',
};

/**
 * An online order's deposit (M14): how much, where it stands and since when, what is left to pay
 * at the branch, and a refund the job is still trying or has given up on. An online order placed
 * before deposits began has none.
 */
export function OrderDeposit({ orderId }: { orderId: number }) {
  const deposit = useGetOrderDeposit(orderId, { query: { meta: { handlesErrors: true } } });

  if (deposit.isPending) {
    return <Skeleton active paragraph={{ rows: 2 }} />;
  }

  if (deposit.isError) {
    if (deposit.error instanceof ApiError && deposit.error.status === 404) {
      return (
        <Typography.Paragraph type="secondary">
          No deposit: this order was placed before online orders took one. The whole total is paid
          at the branch.
        </Typography.Paragraph>
      );
    }

    return <Alert type="error" showIcon title={describeError(deposit.error).title} />;
  }

  const data = deposit.data;
  return (
    <>
      {data.status === 'RefundFailed' && (
        <Alert
          type="error"
          showIcon
          style={{ marginBottom: 16 }}
          title="The refund failed"
          description={`It was tried ${data.refundAttempts} times. ${data.lastError ?? ''} Refund it in the payment provider's dashboard, and tell the customer.`}
        />
      )}
      <Descriptions size="small" column={{ xs: 1, md: 2 }} items={items(data)} />
    </>
  );
}

function items(deposit: OrderDepositResponse) {
  return [
    { key: 'amount', label: 'Amount', children: formatMoney(deposit.amount) },
    {
      key: 'status',
      label: 'Status',
      children: (
        <>
          <Tag color={depositStatusColors[deposit.status]}>
            {depositStatusLabels[deposit.status]}
          </Tag>
          since {formatOrderTime(deposit.changedAt)}
        </>
      ),
    },
    {
      key: 'payAtBranch',
      label: 'Left to pay at the branch',
      children: formatMoney(deposit.payAtBranch),
    },
    ...(deposit.status === 'Pending'
      ? [{ key: 'payBy', label: 'To be paid by', children: formatOrderTime(deposit.payBy) }]
      : []),
    ...(deposit.paidAt === null
      ? []
      : [{ key: 'paidAt', label: 'Paid', children: formatOrderTime(deposit.paidAt) }]),
    ...(deposit.refundedAt === null
      ? []
      : [{ key: 'refundedAt', label: 'Refunded', children: formatOrderTime(deposit.refundedAt) }]),
    ...(deposit.status === 'Refunding' && deposit.refundAttempts > 0
      ? [
          {
            key: 'retry',
            label: 'Refund',
            children: `Failed ${deposit.refundAttempts} ${deposit.refundAttempts === 1 ? 'time' : 'times'}${
              deposit.nextRefundAt === null
                ? ''
                : `; tried again ${formatOrderTime(deposit.nextRefundAt)}`
            }. ${deposit.lastError ?? ''}`,
            span: 'filled' as const,
          },
        ]
      : []),
    { key: 'provider', label: 'Paid through', children: providerLabels[deposit.provider] },
  ];
}

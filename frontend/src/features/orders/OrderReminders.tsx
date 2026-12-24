import { Alert, Skeleton, Typography } from 'antd';
import { useGetOrderReminders } from '../../api/endpoints/orders/orders';
import type { ReminderKind } from '../../api/model';
import { describeError } from '../../app/errors';
import { formatOrderTime } from './orderFormat';

const kindLabels: Record<ReminderKind, string> = {
  PickupTomorrow: 'Pickup reminder',
  ReturnTomorrow: 'Return reminder',
  ReturnOverdue: 'Overdue notice',
  QuoteLapsing: 'Quote ending',
};

/**
 * The reminders the customer was emailed about this order (M19), and why none will be: the branch
 * has them switched off, or the customer has no email address on record.
 */
export function OrderReminders({ orderId }: { orderId: number }) {
  const reminders = useGetOrderReminders(orderId, { query: { meta: { handlesErrors: true } } });

  if (reminders.isPending) {
    return <Skeleton active paragraph={{ rows: 1 }} />;
  }

  if (reminders.isError) {
    return <Alert type="error" showIcon title={describeError(reminders.error).title} />;
  }

  const { branchRemindersEnabled, customerHasEmail, sent } = reminders.data;
  return (
    <>
      {!branchRemindersEnabled && (
        <Typography.Paragraph type="secondary">
          This branch does not send reminders.
        </Typography.Paragraph>
      )}
      {branchRemindersEnabled && !customerHasEmail && (
        <Typography.Paragraph type="secondary">
          The customer has no email address, so no reminders are sent.
        </Typography.Paragraph>
      )}
      {sent.length === 0 ? (
        <Typography.Paragraph>No reminder has been sent.</Typography.Paragraph>
      ) : (
        <ul>
          {sent.map((item) => (
            <li key={item.kind}>
              {kindLabels[item.kind]} sent {formatOrderTime(item.sentAt)}
            </li>
          ))}
        </ul>
      )}
    </>
  );
}

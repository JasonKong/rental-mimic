import { useQueryClient } from '@tanstack/react-query';
import { App, Button, Form, Input, Modal, Popconfirm, Space } from 'antd';
import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import {
  getGetOrderQueryKey,
  getListOrderEventsQueryKey,
  useCancelOrder,
  useCloseOrder,
  useConfirmOrder,
} from '../../api/endpoints/orders/orders';
import type { OrderAction, OrderResponse } from '../../api/model';
import { reportError } from '../../app/errorBus';
import type { ApiError } from '../../app/http';
import { newIdempotencyKey, refreshOrder } from './orderCache';

/** The longest cancellation reason the API keeps. */
export const maxReasonLength = 200;

/** The buttons' order on the page, whatever order the API lists the actions in. */
const actionOrder: OrderAction[] = ['Edit', 'Confirm', 'CheckOut', 'CheckIn', 'Close', 'Cancel'];

/**
 * The order's actions, one button for each the API allows now: the page does not repeat the
 * state machine. Confirm, close and cancel act here; edit, check out and check in open their
 * forms. Every action sends the version that was loaded and a fresh idempotency key.
 */
export function OrderActions({ order }: { order: OrderResponse }) {
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const [cancelling, setCancelling] = useState(false);

  const handlers = (done: string) => ({
    meta: { handlesErrors: true },
    onSuccess: (saved: OrderResponse) => {
      void refreshOrder(queryClient, saved);
      notification.success({ title: `Order ${saved.number} ${done}.` });
      setCancelling(false);
    },
    onError: (error: ApiError) => {
      // Whatever went wrong, the order may have moved on: load it again for its actions.
      void queryClient.invalidateQueries({ queryKey: getGetOrderQueryKey(order.id) });
      void queryClient.invalidateQueries({ queryKey: getListOrderEventsQueryKey(order.id) });
      setCancelling(false);
      if (error.code !== 'STALE_VERSION') {
        reportError(error);
        return;
      }

      notification.warning({
        title: 'Someone else changed this order.',
        description: 'The page now shows their version. Check it and try again.',
      });
    },
  });

  const confirm = useConfirmOrder({ mutation: handlers('confirmed') });
  const close = useCloseOrder({ mutation: handlers('closed') });
  const cancel = useCancelOrder({ mutation: handlers('cancelled') });
  const busy = confirm.isPending || close.isPending || cancel.isPending;
  const headers = () => ({
    'If-Match': `"${order.version}"`,
    'Idempotency-Key': newIdempotencyKey(),
  });

  const buttons: Record<OrderAction, ReactNode> = {
    Edit: (
      <Link to={`/orders/${order.id}/edit`}>
        <Button disabled={busy}>Edit</Button>
      </Link>
    ),
    Confirm: (
      <Button
        type="primary"
        loading={confirm.isPending}
        disabled={busy}
        onClick={() => confirm.mutate({ id: order.id, data: {}, headers: headers() })}
      >
        Confirm
      </Button>
    ),
    CheckOut: (
      <Link to={`/orders/${order.id}/check-out`}>
        <Button type="primary" disabled={busy}>
          Check out
        </Button>
      </Link>
    ),
    CheckIn: (
      <Link to={`/orders/${order.id}/check-in`}>
        <Button type="primary" disabled={busy}>
          Check in
        </Button>
      </Link>
    ),
    Close: (
      <Popconfirm
        title="Close this order?"
        description="Its totals become final."
        okText="Close order"
        cancelText="Not now"
        onConfirm={() => close.mutate({ id: order.id, headers: headers() })}
      >
        <Button type="primary" loading={close.isPending} disabled={busy}>
          Close
        </Button>
      </Popconfirm>
    ),
    Cancel: (
      <Button danger disabled={busy} onClick={() => setCancelling(true)}>
        Cancel order
      </Button>
    ),
  };

  return (
    <>
      <div role="group" aria-label="Order actions">
        <Space wrap>
          {actionOrder
            .filter((action) => order.allowedActions.includes(action))
            .map((action) => (
              <span key={action}>{buttons[action]}</span>
            ))}
        </Space>
      </div>
      {cancelling && (
        <CancelOrderModal
          order={order}
          saving={cancel.isPending}
          onCancel={(reason) =>
            cancel.mutate({ id: order.id, data: { reason }, headers: headers() })
          }
          onClose={() => setCancelling(false)}
        />
      )}
    </>
  );
}

function CancelOrderModal({
  order,
  saving,
  onCancel,
  onClose,
}: {
  order: OrderResponse;
  saving: boolean;
  onCancel: (reason: string | null) => void;
  onClose: () => void;
}) {
  const [form] = Form.useForm<{ reason?: string }>();
  return (
    <Modal
      open
      title={`Cancel order ${order.number}?`}
      okText="Cancel order"
      okButtonProps={{ danger: true }}
      cancelText="Keep the order"
      confirmLoading={saving}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      {order.status === 'Reserved' && <p>Its units are released for other orders.</p>}
      <Form
        form={form}
        layout="vertical"
        onFinish={({ reason }) => onCancel(reason?.trim() ? reason.trim() : null)}
      >
        <Form.Item
          label="Reason (optional)"
          name="reason"
          rules={[{ max: maxReasonLength, message: `Use up to ${maxReasonLength} characters.` }]}
        >
          <Input.TextArea rows={2} maxLength={maxReasonLength} showCount />
        </Form.Item>
      </Form>
    </Modal>
  );
}

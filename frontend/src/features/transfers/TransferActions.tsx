import { useQueryClient } from '@tanstack/react-query';
import { App, Button, Form, Input, Modal, Popconfirm, Space } from 'antd';
import { useState, type ReactNode } from 'react';
import {
  getGetTransferQueryKey,
  useCancelTransfer,
  useDispatchTransfer,
  useReceiveTransfer,
} from '../../api/endpoints/transfers/transfers';
import type { TransferAction, TransferResponse } from '../../api/model';
import { reportError } from '../../app/errorBus';
import type { ApiError } from '../../app/http';
import { useIdempotencyKeys } from '../../app/idempotency';
import { refreshTransfer } from './transferCache';
import { maxTransferNoteLength } from './transferFormat';

/** The buttons' order on the page, whatever order the API lists the actions in. */
const actionOrder: TransferAction[] = ['Dispatch', 'Receive', 'Cancel'];

/**
 * The transfer's actions, one button for each the API allows the user now. Each sends the
 * version that was loaded and an idempotency key, the same one when the same request is sent
 * again after the connection failed.
 */
export function TransferActions({ transfer }: { transfer: TransferResponse }) {
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const [cancelling, setCancelling] = useState(false);
  const keys = useIdempotencyKeys();

  const handlers = (done: string) => ({
    meta: { handlesErrors: true },
    onSuccess: (saved: TransferResponse) => {
      keys.settle();
      void refreshTransfer(queryClient, saved);
      notification.success({ title: `Transfer ${saved.number} ${done}.` });
      setCancelling(false);
    },
    onError: (error: ApiError) => {
      keys.settle(error);
      // Whatever went wrong, the transfer may have moved on: load it again for its actions.
      void queryClient.invalidateQueries({ queryKey: getGetTransferQueryKey(transfer.id) });
      setCancelling(false);
      if (error.code !== 'STALE_VERSION') {
        reportError(error);
        return;
      }

      notification.warning({
        title: 'Someone else changed this transfer.',
        description: 'The page now shows their version. Check it and try again.',
      });
    },
  });

  const dispatch = useDispatchTransfer({ mutation: handlers('dispatched') });
  const receive = useReceiveTransfer({ mutation: handlers('received') });
  const cancel = useCancelTransfer({ mutation: handlers('cancelled') });
  const busy = dispatch.isPending || receive.isPending || cancel.isPending;
  const headers = (action: TransferAction, body?: unknown) => ({
    'If-Match': `"${transfer.version}"`,
    'Idempotency-Key': keys.keyFor({ action, version: transfer.version, body }),
  });
  const units = `${transfer.units.length} ${transfer.units.length === 1 ? 'unit' : 'units'}`;

  const buttons: Record<TransferAction, ReactNode> = {
    Dispatch: (
      <Popconfirm
        title={`Dispatch ${units} to ${transfer.to.code}?`}
        description={`They can no longer be booked at ${transfer.from.code}.`}
        okText="Dispatch units"
        cancelText="Not now"
        onConfirm={() => dispatch.mutate({ id: transfer.id, headers: headers('Dispatch') })}
      >
        <Button type="primary" loading={dispatch.isPending} disabled={busy}>
          Dispatch
        </Button>
      </Popconfirm>
    ),
    Receive: (
      <Popconfirm
        title={`Receive ${units} at ${transfer.to.code}?`}
        description="They are free to book here from now on."
        okText="Receive units"
        cancelText="Not now"
        onConfirm={() => receive.mutate({ id: transfer.id, headers: headers('Receive') })}
      >
        <Button type="primary" loading={receive.isPending} disabled={busy}>
          Receive
        </Button>
      </Popconfirm>
    ),
    Cancel: (
      <Button danger disabled={busy} onClick={() => setCancelling(true)}>
        Cancel transfer
      </Button>
    ),
  };

  return (
    <>
      <div role="group" aria-label="Transfer actions">
        <Space wrap>
          {actionOrder
            .filter((action) => transfer.allowedActions.includes(action))
            .map((action) => (
              <span key={action}>{buttons[action]}</span>
            ))}
        </Space>
      </div>
      {cancelling && (
        <CancelTransferModal
          transfer={transfer}
          saving={cancel.isPending}
          onCancel={(reason) =>
            cancel.mutate({
              id: transfer.id,
              data: { reason },
              headers: headers('Cancel', { reason }),
            })
          }
          onClose={() => setCancelling(false)}
        />
      )}
    </>
  );
}

function CancelTransferModal({
  transfer,
  saving,
  onCancel,
  onClose,
}: {
  transfer: TransferResponse;
  saving: boolean;
  onCancel: (reason: string | null) => void;
  onClose: () => void;
}) {
  const [form] = Form.useForm<{ reason?: string }>();
  return (
    <Modal
      open
      title={`Cancel transfer ${transfer.number}?`}
      okText="Cancel transfer"
      okButtonProps={{ danger: true }}
      cancelText="Keep the transfer"
      confirmLoading={saving}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <p>Its units are released and stay at {transfer.from.code}.</p>
      <Form
        form={form}
        layout="vertical"
        onFinish={({ reason }) => onCancel(reason?.trim() ? reason.trim() : null)}
      >
        <Form.Item
          label="Reason (optional)"
          name="reason"
          rules={[
            {
              max: maxTransferNoteLength,
              message: `Use up to ${maxTransferNoteLength} characters.`,
            },
          ]}
        >
          <Input.TextArea rows={2} maxLength={maxTransferNoteLength} showCount />
        </Form.Item>
      </Form>
    </Modal>
  );
}

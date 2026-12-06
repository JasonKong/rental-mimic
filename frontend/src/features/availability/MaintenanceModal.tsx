import { useQueryClient } from '@tanstack/react-query';
import { App, Form, Input, Modal, Select, Typography, type FormRule } from 'antd';
import { useRef } from 'react';
import { useCreateMaintenanceBlock } from '../../api/endpoints/availability/availability';
import type { TimelineAsset } from '../../api/model';
import { requiredText } from '../../app/formRules';
import { ApiError } from '../../app/http';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateAvailability } from './availabilityCache';

interface MaintenanceValues {
  assetIds: number[];
  startAt: string;
  endAt: string;
  note: string;
}

const maxAssets = 20;

/** The maintenance dialog's checks, with the API's messages. The API checks everything again. */
const maintenanceRules = {
  assetIds: [
    {
      required: true,
      type: 'array',
      min: 1,
      max: maxAssets,
      message: `Choose 1 to ${maxAssets} different assets.`,
    },
  ],
  startAt: [{ required: true, message: 'Choose when it starts.' }],
  endAt: [
    { required: true, message: 'Choose when it ends.' },
    ({ getFieldValue }) => ({
      validator: (_, value: string | undefined) =>
        !value || !getFieldValue('startAt') || value > getFieldValue('startAt')
          ? Promise.resolve()
          : Promise.reject(new Error('End after the start.')),
    }),
  ],
  note: requiredText('Say what the maintenance is.', 200),
} satisfies Record<keyof MaintenanceValues, FormRule[]>;

/**
 * Blocks assets of one branch for maintenance, from one time to another on the branch's clock.
 * The request carries an idempotency key, so sending it again after a lost answer blocks once;
 * once the API has answered, a changed request gets a new key.
 */
export function MaintenanceModal({
  assets,
  start,
  timeZone,
  onClose,
}: {
  assets: TimelineAsset[];
  start: string;
  timeZone: string;
  onClose: () => void;
}) {
  const [form] = Form.useForm<MaintenanceValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const idempotencyKey = useRef<string | null>(null);
  const block = useCreateMaintenanceBlock({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void invalidateAvailability(queryClient);
        notification.success({
          title: `${saved.assets.map((asset) => asset.assetTag).join(', ')} blocked for maintenance.`,
        });
        onClose();
      },
      onError: (error) => {
        if (error instanceof ApiError) {
          idempotencyKey.current = null;
        }

        if (error instanceof ApiError && error.code === 'CONFLICT') {
          form.setFields([{ name: 'assetIds', errors: [error.problem.detail ?? error.message] }]);
          return;
        }

        handleFormError(error);
      },
    },
  });

  return (
    <Modal
      open
      title="Block for maintenance"
      okText="Block"
      confirmLoading={block.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">
        {`Times are on the branch's clock (${timeZone}). A block may cover any time, closed days included, and the assets cannot be held or hired while it lasts.`}
      </Typography.Paragraph>
      <Form<MaintenanceValues>
        form={form}
        layout="vertical"
        initialValues={{ assetIds: [], startAt: `${start}T08:00`, endAt: `${start}T17:00` }}
        onFinish={(values) => {
          idempotencyKey.current ??= crypto.randomUUID();
          block.mutate({
            data: { ...values, note: values.note.trim() },
            headers: { 'Idempotency-Key': idempotencyKey.current },
          });
        }}
      >
        <Form.Item label="Assets" name="assetIds" rules={maintenanceRules.assetIds}>
          <Select
            mode="multiple"
            placeholder="Choose assets"
            options={assets.map((asset) => ({ value: asset.assetId, label: asset.assetTag }))}
          />
        </Form.Item>
        <Form.Item label="Starts" name="startAt" rules={maintenanceRules.startAt}>
          <Input type="datetime-local" />
        </Form.Item>
        <Form.Item
          label="Ends"
          name="endAt"
          dependencies={['startAt']}
          rules={maintenanceRules.endAt}
        >
          <Input type="datetime-local" />
        </Form.Item>
        <Form.Item label="Note" name="note" rules={maintenanceRules.note}>
          <Input maxLength={200} showCount placeholder="Annual service" />
        </Form.Item>
      </Form>
    </Modal>
  );
}

import { useQueryClient } from '@tanstack/react-query';
import { App, Form, Input, InputNumber, Modal, Radio, Typography } from 'antd';
import { useOpenRepair, useScheduleRepair } from '../../api/endpoints/catalogue/catalogue';
import type { AssetResponse } from '../../api/model';
import type { ApiError } from '../../app/http';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { getGetAssetQueryKey } from '../../api/endpoints/catalogue/catalogue';
import { refreshAfterRepair } from '../branches/repairCache';

interface Values {
  description: string;
  when: 'now' | 'later';
  startAt?: string;
  days?: number;
}

/**
 * Sends a unit that is in service for repair (M20): opens its repair, which puts it under repair.
 * Or books one to start later (M22), which holds those days and leaves the unit in service.
 */
export function SendForRepairModal({
  asset,
  onClose,
}: {
  asset: AssetResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<Values>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const when = Form.useWatch('when', form);
  const done = (title: string) => {
    void refreshAfterRepair(queryClient);
    void queryClient.invalidateQueries({ queryKey: getGetAssetQueryKey(asset.id) });
    notification.success({ title });
    onClose();
  };
  const refused = (error: ApiError) => {
    if (error.code === 'CONFLICT' || error.code === 'INVALID_TRANSITION') {
      notification.warning({
        title: 'This unit cannot be sent for repair now.',
        description: error.problem.detail ?? error.message,
      });
      void queryClient.invalidateQueries({ queryKey: getGetAssetQueryKey(asset.id) });
      onClose();
      return;
    }

    handleFormError(error);
  };
  const open = useOpenRepair({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: () => done(`${asset.assetTag} is under repair.`),
      onError: refused,
    },
  });
  const book = useScheduleRepair({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: () => done(`A repair of ${asset.assetTag} is booked.`),
      onError: refused,
    },
  });

  return (
    <Modal
      open
      title={`Send ${asset.assetTag} for repair`}
      okText={when === 'later' ? 'Book the repair' : 'Send for repair'}
      confirmLoading={open.isPending || book.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">
        {when === 'later'
          ? 'The unit stays in service and cannot be hired on those days.'
          : 'The unit cannot be held or hired until its repair is closed.'}
      </Typography.Paragraph>
      <Form<Values>
        form={form}
        layout="vertical"
        initialValues={{ when: 'now', days: 1 }}
        onFinish={(values) => {
          if (values.when === 'now') {
            open.mutate({ id: asset.id, data: { description: values.description } });
            return;
          }

          book.mutate({
            id: asset.id,
            data: {
              description: values.description,
              startAt: values.startAt ?? '',
              days: values.days ?? 1,
            },
          });
        }}
      >
        <Form.Item label="When" name="when">
          <Radio.Group
            options={[
              { value: 'now', label: 'Now' },
              { value: 'later', label: 'Book for later' },
            ]}
          />
        </Form.Item>
        {when === 'later' && (
          <>
            <Form.Item
              label="Starts (branch time)"
              name="startAt"
              rules={[{ required: true, message: 'Choose when it starts.' }]}
            >
              <Input type="datetime-local" />
            </Form.Item>
            <Form.Item
              label="Days"
              name="days"
              rules={[{ required: true, message: 'Enter the number of days.' }]}
            >
              <InputNumber min={1} max={60} precision={0} />
            </Form.Item>
          </>
        )}
        <Form.Item
          label="What is wrong"
          name="description"
          rules={[
            { required: true, whitespace: true, message: 'Describe what is wrong.' },
            { max: 500, message: 'Use at most 500 characters.' },
          ]}
        >
          <Input.TextArea maxLength={500} showCount rows={3} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

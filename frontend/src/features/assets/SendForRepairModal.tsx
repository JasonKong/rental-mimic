import { useQueryClient } from '@tanstack/react-query';
import { App, Form, Input, Modal, Typography } from 'antd';
import { useOpenRepair } from '../../api/endpoints/catalogue/catalogue';
import type { AssetResponse } from '../../api/model';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { getGetAssetQueryKey } from '../../api/endpoints/catalogue/catalogue';
import { refreshAfterRepair } from '../branches/repairCache';

interface Values {
  description: string;
}

/** Sends a unit that is in service for repair (M20): opens its repair, which puts it under repair. */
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
  const open = useOpenRepair({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: () => {
        void refreshAfterRepair(queryClient);
        void queryClient.invalidateQueries({ queryKey: getGetAssetQueryKey(asset.id) });
        notification.success({ title: `${asset.assetTag} is under repair.` });
        onClose();
      },
      onError: (error) => {
        if (error.code === 'CONFLICT' || error.code === 'INVALID_TRANSITION') {
          notification.warning({
            title: 'This unit cannot be sent for repair now.',
            description: error.message,
          });
          void queryClient.invalidateQueries({ queryKey: getGetAssetQueryKey(asset.id) });
          onClose();
          return;
        }

        handleFormError(error);
      },
    },
  });

  return (
    <Modal
      open
      title={`Send ${asset.assetTag} for repair`}
      okText="Send for repair"
      confirmLoading={open.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">
        The unit cannot be held or hired until its repair is closed.
      </Typography.Paragraph>
      <Form<Values>
        form={form}
        layout="vertical"
        onFinish={({ description }) => open.mutate({ id: asset.id, data: { description } })}
      >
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

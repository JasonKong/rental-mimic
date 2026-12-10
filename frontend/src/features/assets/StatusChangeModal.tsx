import { useQueryClient } from '@tanstack/react-query';
import { Alert, App, Form, Input, Modal, Radio } from 'antd';
import { getGetAssetQueryKey, useChangeAssetStatus } from '../../api/endpoints/catalogue/catalogue';
import { AssetStatus, type AssetResponse } from '../../api/model';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { refreshAsset } from './assetCache';
import { assetRules } from './assetRules';
import { assetStatusLabels } from './assetStatus';

interface StatusChangeValues {
  status: AssetStatus;
  reason: string;
}

/** Moves the asset to another status, with a reason. Retired is final, so it asks for care. */
export function StatusChangeModal({
  asset,
  onClose,
}: {
  asset: AssetResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<StatusChangeValues>();
  const chosen = Form.useWatch('status', form);
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const change = useChangeAssetStatus({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void refreshAsset(queryClient, saved);
        notification.success({
          title: `${saved.assetTag} is now ${assetStatusLabels[saved.status].toLowerCase()}.`,
        });
        onClose();
      },
      onError: (error) => {
        if (error.code !== 'STALE_VERSION') {
          handleFormError(error);
          return;
        }

        notification.warning({
          title: 'Someone else changed this asset.',
          description: 'It now shows their version. Check its status and try again.',
        });
        void queryClient.invalidateQueries({ queryKey: getGetAssetQueryKey(asset.id) });
        onClose();
      },
    },
  });

  // A unit goes under repair and comes back through its repair (M20), so only Retired is chosen here.
  const choices = Object.values(AssetStatus).filter(
    (status) => status !== asset.status && status !== 'UnderRepair',
  );

  return (
    <Modal
      open
      title={`Change the status of ${asset.assetTag}`}
      okText="Change status"
      okButtonProps={{ danger: chosen === 'Retired' }}
      confirmLoading={change.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Form<StatusChangeValues>
        form={form}
        layout="vertical"
        onFinish={({ status, reason }) =>
          change.mutate({
            id: asset.id,
            data: { status, reason },
            headers: { 'If-Match': `"${asset.version}"` },
          })
        }
      >
        <Form.Item label="New status" name="status" rules={assetRules.status}>
          <Radio.Group
            options={choices.map((status) => ({ value: status, label: assetStatusLabels[status] }))}
          />
        </Form.Item>
        {chosen === 'Retired' && (
          <Alert
            type="warning"
            showIcon
            title="Retired is final: a retired asset cannot go back into service."
            style={{ marginBottom: 16 }}
          />
        )}
        <Form.Item label="Reason" name="reason" rules={assetRules.reason}>
          <Input.TextArea rows={2} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

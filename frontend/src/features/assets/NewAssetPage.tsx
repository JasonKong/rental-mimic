import { App, Card, Form, Input, Select, Button, Typography } from 'antd';
import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router';
import { useCreateAsset } from '../../api/endpoints/catalogue/catalogue';
import { ForbiddenPage } from '../../app/ErrorPages';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { useBranchOptions } from '../branches/useBranchOptions';
import { ProductPicker } from '../catalogue/ProductPicker';
import { refreshAsset } from './assetCache';
import { assetRules } from './assetRules';

interface NewAssetValues {
  assetTag: string;
  productId: number;
  branchId: number;
  serialNumber: string;
  acquiredOn: string;
}

/** Adding assets is for admins only. */
export function NewAssetPage() {
  const me = useSession();
  return isAdmin(me) ? <NewAsset /> : <ForbiddenPage />;
}

function NewAsset() {
  const [form] = Form.useForm<NewAssetValues>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const branchOptions = useBranchOptions();
  const create = useCreateAsset({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error: unknown) => handleFormError(error),
      onSuccess: (asset) => {
        void refreshAsset(queryClient, asset);
        notification.success({ title: `Asset ${asset.assetTag} added.` });
        void navigate(`/assets/${asset.id}`);
      },
    },
  });

  return (
    <Card>
      <Link to="/assets">All assets</Link>
      <Typography.Title level={3}>New asset</Typography.Title>
      <Form<NewAssetValues>
        form={form}
        layout="vertical"
        style={{ maxWidth: 480 }}
        onFinish={(data) => create.mutate({ data })}
      >
        <Form.Item
          label="Asset tag"
          name="assetTag"
          rules={assetRules.assetTag}
          normalize={(value?: string) => value?.toUpperCase()}
          extra="Three capital letters, a hyphen and four digits, such as EXC-0042. It never changes."
        >
          <Input maxLength={8} />
        </Form.Item>
        <Form.Item label="Product" name="productId" rules={assetRules.productId}>
          <ProductPicker />
        </Form.Item>
        <Form.Item
          label="Branch"
          name="branchId"
          rules={assetRules.branchId}
          extra="An asset stays at the branch it is added to."
        >
          <Select placeholder="Choose a branch" options={branchOptions} />
        </Form.Item>
        <Form.Item label="Serial number" name="serialNumber" rules={assetRules.serialNumber}>
          <Input />
        </Form.Item>
        <Form.Item label="Acquired on" name="acquiredOn" rules={assetRules.acquiredOn}>
          <Input type="date" />
        </Form.Item>
        <Button type="primary" htmlType="submit" loading={create.isPending}>
          Add asset
        </Button>
      </Form>
    </Card>
  );
}

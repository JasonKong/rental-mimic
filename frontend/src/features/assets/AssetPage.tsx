import { SwapOutlined, ToolOutlined } from '@ant-design/icons';
import { useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Card,
  Descriptions,
  Flex,
  Form,
  Input,
  Skeleton,
  Table,
  Typography,
} from 'antd';
import { useState } from 'react';
import { Link, useParams } from 'react-router';
import {
  getGetAssetQueryKey,
  useGetAsset,
  useListAssetStatusChanges,
  useUpdateAsset,
} from '../../api/endpoints/catalogue/catalogue';
import type { AssetResponse, AssetStatusChangeResponse } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { formatInstant } from '../../app/format';
import { canManageBranch, canWorkAt, isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { refreshAsset } from './assetCache';
import { assetRules } from './assetRules';
import { assetStatusLabels } from './assetStatus';
import { AssetRepairs } from './AssetRepairs';
import { AssetStatusTag } from './AssetStatusTag';
import { SendForRepairModal } from './SendForRepairModal';
import { StatusChangeModal } from './StatusChangeModal';

/** One asset: its details, its status (changed by those who may) and the status history. */
export function AssetPage() {
  const { id } = useParams();
  if (id === undefined || !/^[1-9][0-9]{0,8}$/.test(id)) {
    return <NotFoundPage />;
  }

  return <Asset key={id} id={Number(id)} />;
}

function Asset({ id }: { id: number }) {
  const me = useSession();
  const asset = useGetAsset(id, { query: { meta: { handlesErrors: true } } });
  const [changing, setChanging] = useState(false);
  const [sending, setSending] = useState(false);

  if (asset.isPending) {
    return <Skeleton active />;
  }

  if (asset.isError) {
    return <ErrorResult error={asset.error} />;
  }

  const data = asset.data;
  const mayChangeStatus = canManageBranch(me, data) && data.status === 'InService';
  const mayWork = canWorkAt(me, { id: data.branchId, regionId: data.regionId });
  const maySendForRepair = mayWork && data.status === 'InService';
  return (
    <Flex vertical gap="middle">
      <Card>
        <Link to="/assets">All assets</Link>
        <Flex justify="space-between" align="center">
          <Flex align="center" gap="small">
            <Typography.Title level={3}>{data.assetTag}</Typography.Title>
            <AssetStatusTag status={data.status} />
          </Flex>
          <Flex gap="small">
            {maySendForRepair && (
              <Button icon={<ToolOutlined />} onClick={() => setSending(true)}>
                Send for repair
              </Button>
            )}
            {mayChangeStatus && (
              <Button icon={<SwapOutlined />} onClick={() => setChanging(true)}>
                Change status
              </Button>
            )}
          </Flex>
        </Flex>
        <Typography.Paragraph type="secondary">
          <Link to={`/catalogue/products/${data.productId}`}>
            {data.productSku} {data.productName}
          </Link>{' '}
          at {data.branchCode} {data.branchName}
        </Typography.Paragraph>
        {isAdmin(me) ? (
          <EditAsset key={data.version} asset={data} />
        ) : (
          <Descriptions
            column={1}
            items={[
              { key: 'serial', label: 'Serial number', children: data.serialNumber },
              { key: 'acquired', label: 'Acquired on', children: data.acquiredOn },
            ]}
          />
        )}
      </Card>
      {mayWork && (
        <Card title="Repairs">
          <AssetRepairs asset={data} />
        </Card>
      )}
      <Card title="Status history">
        <StatusHistory asset={data} />
      </Card>
      {changing && <StatusChangeModal asset={data} onClose={() => setChanging(false)} />}
      {sending && <SendForRepairModal asset={data} onClose={() => setSending(false)} />}
    </Flex>
  );
}

interface AssetFormValues {
  serialNumber: string;
  acquiredOn: string;
}

/** Admins correct the serial number and acquisition date; the tag, product and branch are fixed. */
function EditAsset({ asset }: { asset: AssetResponse }) {
  const [form] = Form.useForm<AssetFormValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const update = useUpdateAsset({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void refreshAsset(queryClient, saved);
        notification.success({ title: `Asset ${saved.assetTag} saved.` });
      },
      onError: (error) => {
        if (error.code !== 'STALE_VERSION') {
          handleFormError(error);
          return;
        }

        notification.warning({
          title: 'Someone else changed this asset.',
          description: 'The form now shows their version. Make your change again and save.',
        });
        void queryClient.invalidateQueries({ queryKey: getGetAssetQueryKey(asset.id) });
      },
    },
  });

  return (
    <Form<AssetFormValues>
      form={form}
      layout="inline"
      initialValues={asset}
      onFinish={({ serialNumber, acquiredOn }) =>
        update.mutate({
          id: asset.id,
          data: { serialNumber, acquiredOn },
          headers: { 'If-Match': `"${asset.version}"` },
        })
      }
    >
      <Form.Item label="Serial number" name="serialNumber" rules={assetRules.serialNumber}>
        <Input style={{ width: 220 }} />
      </Form.Item>
      <Form.Item label="Acquired on" name="acquiredOn" rules={assetRules.acquiredOn}>
        <Input type="date" />
      </Form.Item>
      <Button type="primary" htmlType="submit" loading={update.isPending}>
        Save
      </Button>
    </Form>
  );
}

/** Newest first, in the branch's time zone. */
function StatusHistory({ asset }: { asset: AssetResponse }) {
  const history = useListAssetStatusChanges(asset.id);
  return (
    <Table<AssetStatusChangeResponse>
      rowKey="id"
      size="small"
      pagination={false}
      loading={history.isPending}
      dataSource={history.data}
      locale={{ emptyText: 'The status has not changed since the asset was added.' }}
      columns={[
        {
          key: 'at',
          title: 'When',
          render: (_, change) => formatInstant(change.at, asset.timeZoneId),
        },
        {
          key: 'change',
          title: 'Change',
          render: (_, change) =>
            `${assetStatusLabels[change.fromStatus]} → ${assetStatusLabels[change.toStatus]}`,
        },
        { key: 'reason', title: 'Reason', dataIndex: 'reason' },
        { key: 'by', title: 'By', dataIndex: 'byName' },
      ]}
    />
  );
}

import { Card, Descriptions, Flex, Skeleton, Space, Table, Typography } from 'antd';
import type { ReactNode } from 'react';
import { Link, useParams } from 'react-router';
import { useGetTransfer } from '../../api/endpoints/transfers/transfers';
import type { TransferPerson, TransferResponse, TransferUnit } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { readId } from '../../app/listParams';
import { AssetStatusTag } from '../assets/AssetStatusTag';
import { formatOrderTime } from '../orders/orderFormat';
import { TransferActions } from './TransferActions';
import { TransferStatusTag } from './TransferStatusTag';

/**
 * One transfer: its branches, its planned and actual times, each on its branch's clock, its
 * units, and the actions the user may take now.
 */
export function TransferPage() {
  const id = readId(useParams().id ?? null);
  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <Transfer key={id} id={id} />;
}

function Transfer({ id }: { id: number }) {
  const transfer = useGetTransfer(id, { query: { meta: { handlesErrors: true } } });
  if (transfer.isPending) {
    return <Skeleton active />;
  }

  if (transfer.isError) {
    return <ErrorResult error={transfer.error} />;
  }

  const data = transfer.data;
  return (
    <Card>
      <Link to="/transfers">All transfers</Link>
      <Flex justify="space-between" align="center" wrap gap="middle">
        <Flex align="center" gap="small">
          <Typography.Title level={3}>Transfer {data.number}</Typography.Title>
          <TransferStatusTag status={data.status} />
        </Flex>
        <TransferActions transfer={data} />
      </Flex>
      <TransferHeader transfer={data} />
      <section aria-label="Units" style={{ marginTop: 24 }}>
        <Typography.Title level={4}>Units ({data.units.length})</Typography.Title>
        <Table<TransferUnit>
          rowKey="assetId"
          size="small"
          pagination={false}
          dataSource={data.units}
          scroll={{ x: 'max-content' }}
          columns={[
            {
              key: 'tag',
              title: 'Unit',
              render: (_, unit) => <Link to={`/assets/${unit.assetId}`}>{unit.assetTag}</Link>,
            },
            {
              key: 'product',
              title: 'Product',
              render: (_, unit) => `${unit.sku} ${unit.productName}`,
            },
            {
              key: 'status',
              title: 'Status',
              render: (_, unit) => <AssetStatusTag status={unit.status} />,
            },
          ]}
        />
      </section>
    </Card>
  );
}

const by = (person: TransferPerson | null) => (person ? ` by ${person.name}` : '');

function TransferHeader({ transfer }: { transfer: TransferResponse }) {
  const item = (key: string, label: string, children: ReactNode) => ({ key, label, children });
  const branch = (b: TransferResponse['from']) => (
    <Space size={4}>
      <Link to={`/branches/${b.id}`}>
        {b.code} {b.name}
      </Link>
      <Typography.Text type="secondary">({b.timeZoneId})</Typography.Text>
    </Space>
  );
  return (
    <Descriptions
      size="small"
      column={{ xs: 1, md: 2 }}
      items={[
        item('from', 'From', branch(transfer.from)),
        item('to', 'To', branch(transfer.to)),
        item('dispatch', 'Planned dispatch', formatOrderTime(transfer.dispatchAt)),
        item('arrival', 'Planned arrival', formatOrderTime(transfer.arriveAt)),
        ...(transfer.dispatchedAt === null
          ? []
          : [
              item(
                'dispatched',
                'Dispatched',
                `${formatOrderTime(transfer.dispatchedAt)}${by(transfer.dispatchedBy)}`,
              ),
            ]),
        ...(transfer.receivedAt === null
          ? []
          : [
              item(
                'received',
                'Received',
                `${formatOrderTime(transfer.receivedAt)}${by(transfer.receivedBy)}`,
              ),
            ]),
        ...(transfer.cancelledAt === null
          ? []
          : [
              item(
                'cancelled',
                'Cancelled',
                `${formatOrderTime(transfer.cancelledAt)}${by(transfer.cancelledBy)}${
                  transfer.cancelReason ? `: ${transfer.cancelReason}` : ''
                }`,
              ),
            ]),
        ...(transfer.note === null
          ? []
          : [{ ...item('note', 'Note', transfer.note), span: 'filled' as const }]),
      ]}
    />
  );
}

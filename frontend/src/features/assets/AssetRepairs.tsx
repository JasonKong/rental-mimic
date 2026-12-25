import { Table, Tag } from 'antd';
import { Link } from 'react-router';
import { useListAssetRepairs } from '../../api/endpoints/catalogue/catalogue';
import type { AssetResponse, RepairResponse } from '../../api/model';
import { formatOrderTime } from '../orders/orderFormat';

/** A unit's repairs, newest first (M20); an open one links to its branch's repairs. */
export function AssetRepairs({ asset }: { asset: AssetResponse }) {
  const repairs = useListAssetRepairs(asset.id);
  return (
    <Table<RepairResponse>
      rowKey="id"
      size="small"
      pagination={false}
      loading={repairs.isPending}
      dataSource={repairs.data}
      locale={{ emptyText: 'This unit has not been repaired.' }}
      columns={[
        { key: 'opened', title: 'Opened', render: (_, r) => formatOrderTime(r.openedAt) },
        { key: 'description', title: 'What was wrong', dataIndex: 'description' },
        {
          key: 'order',
          title: 'Order',
          render: (_, r) =>
            r.orderId === null ? null : <Link to={`/orders/${r.orderId}`}>Order</Link>,
        },
        {
          key: 'state',
          title: 'State',
          render: (_, r) =>
            r.status === 'Scheduled' ? (
              <Link to={`/branches/${r.branchId}?tab=repairs`}>
                <Tag color="blue">
                  Booked for {r.scheduledStartAt && formatOrderTime(r.scheduledStartAt)}
                </Tag>
              </Link>
            ) : r.status === 'Cancelled' ? (
              <Tag>Cancelled</Tag>
            ) : r.status === 'Open' ? (
              <Link to={`/branches/${r.branchId}?tab=repairs`}>
                <Tag color="orange">
                  Open for {r.daysOpen} {r.daysOpen === 1 ? 'day' : 'days'}
                </Tag>
              </Link>
            ) : (
              <Tag color={r.outcome === 'Retired' ? 'default' : 'green'}>{r.outcome}</Tag>
            ),
        },
        {
          key: 'cost',
          title: 'Cost',
          render: (_, r) => (r.cost === null ? null : `${r.currency} ${r.cost.toFixed(2)}`),
        },
        { key: 'note', title: 'Note', dataIndex: 'closingNote' },
      ]}
    />
  );
}

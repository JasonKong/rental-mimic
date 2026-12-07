import { Table, Tag } from 'antd';
import { Link } from 'react-router';
import type { OrderResponse, OrderUnit } from '../../api/model';
import { AssetStatusTag } from '../assets/AssetStatusTag';
import { formatOrderTime } from './orderFormat';
import { returnConditionLabels } from './orderStatus';

type UnitRow = OrderUnit & { product: string };

/** The units assigned to the order's lines, with when each went out and came back, and how. */
export function OrderUnitsTable({ order }: { order: OrderResponse }) {
  const rows: UnitRow[] = order.lines.flatMap((line) =>
    line.assets.map((unit) => ({ ...unit, product: `${line.sku} ${line.productName}` })),
  );

  return (
    <Table<UnitRow>
      rowKey="assetId"
      size="small"
      pagination={false}
      scroll={{ x: 'max-content' }}
      dataSource={rows}
      locale={{
        emptyText:
          order.status === 'Quote'
            ? 'Units are assigned when the quote is confirmed.'
            : 'No units are assigned.',
      }}
      columns={[
        {
          key: 'unit',
          title: 'Unit',
          render: (_, unit) => <Link to={`/assets/${unit.assetId}`}>{unit.assetTag}</Link>,
        },
        { key: 'product', title: 'Product', dataIndex: 'product' },
        {
          key: 'status',
          title: 'Asset status',
          render: (_, unit) => <AssetStatusTag status={unit.assetStatus} />,
        },
        {
          key: 'pickedUp',
          title: 'Picked up',
          render: (_, unit) => (unit.pickedUpAt === null ? '' : formatOrderTime(unit.pickedUpAt)),
        },
        {
          key: 'returned',
          title: 'Returned',
          render: (_, unit) =>
            unit.returnedAt !== null ? (
              formatOrderTime(unit.returnedAt)
            ) : order.status === 'OnRent' ? (
              <Tag>Still out</Tag>
            ) : (
              ''
            ),
        },
        {
          key: 'condition',
          title: 'Condition',
          render: (_, unit) =>
            unit.returnCondition && (
              <Tag color={unit.returnCondition === 'Damaged' ? 'red' : 'green'}>
                {returnConditionLabels[unit.returnCondition]}
              </Tag>
            ),
        },
        { key: 'note', title: 'Note', render: (_, unit) => unit.returnNote ?? '' },
      ]}
    />
  );
}

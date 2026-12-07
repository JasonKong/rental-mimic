import { Table, Tag } from 'antd';
import type { OrderLinePart, OrderResponse } from '../../api/model';
import { RateTag } from '../quotes/PriceTables';
import { describeTime, describeUnit } from '../quotes/quoteFormat';
import { formatOrderTime } from './orderFormat';

type PartRow = OrderLinePart & { key: string; product: string };

/**
 * The parts of each line whose units came back at different times (M8): each part's units, when
 * they came back or that they are still out, and its working, as the API sent them.
 */
export function OrderLinePartsTable({ order }: { order: OrderResponse }) {
  const rows: PartRow[] = order.lines
    .filter((line) => line.parts.length > 1)
    .flatMap((line) =>
      line.parts.map((part, index) => ({
        ...part,
        key: `${line.id}-${index}`,
        product: `${line.sku} ${line.productName}`,
      })),
    );

  return (
    <Table<PartRow>
      rowKey="key"
      size="small"
      pagination={false}
      scroll={{ x: 'max-content' }}
      dataSource={rows}
      columns={[
        { key: 'product', title: 'Product', dataIndex: 'product' },
        { key: 'units', title: 'Units', render: (_, part) => part.assetTags.join(', ') },
        {
          key: 'returned',
          title: 'Returned',
          render: (_, part) =>
            part.returnedAt === null ? <Tag>Still out</Tag> : formatOrderTime(part.returnedAt),
        },
        { key: 'time', title: 'Chargeable time', render: (_, part) => describeTime(part) },
        {
          key: 'charged',
          title: 'Charged as',
          render: (_, part) => (
            <>
              <RateTag rate={part.rate} />
              {part.units.map(describeUnit).join(', ')}
            </>
          ),
        },
        {
          key: 'rental',
          title: 'Rental charge (each)',
          align: 'right',
          render: (_, part) => part.rentalCharge.amount,
        },
        {
          key: 'gross',
          title: 'Gross',
          align: 'right',
          render: (_, part) => (
            <>
              {part.minimumChargeApplied && <Tag color="orange">Minimum applied</Tag>}
              {part.gross.amount}
            </>
          ),
        },
      ]}
    />
  );
}

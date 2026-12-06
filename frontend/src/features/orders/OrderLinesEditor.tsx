import { DeleteOutlined } from '@ant-design/icons';
import { Button, Flex, InputNumber, Space, Spin, Typography } from 'antd';
import { useGetAvailability } from '../../api/endpoints/availability/availability';
import { FreeCount } from '../availability/FreeCount';
import { ProductPicker } from '../catalogue/ProductPicker';
import { maxLines, maxQuantity, type QuoteLineInput } from '../quotes/quoteParams';

interface Period {
  branchId: number;
  from: string;
  to: string;
}

/** How many of the line's product are free at the branch for the period, and whether that is enough. */
function LineAvailability({ period, line }: { period: Period; line: QuoteLineInput }) {
  const availability = useGetAvailability({ ...period, productId: line.productId });
  if (availability.data === undefined) {
    return availability.isError ? null : <Spin size="small" />;
  }

  const { free, inService } = availability.data;
  return (
    <Space>
      <FreeCount free={free} inService={inService} />
      {free < line.quantity && <Typography.Text type="danger">Not enough free</Typography.Text>}
    </Space>
  );
}

/**
 * The order's lines: a product and a quantity each, each product once, with how many are free
 * for the period, from the API, as the lines change.
 */
export function OrderLinesEditor({
  lines,
  onChange,
  period,
}: {
  lines: QuoteLineInput[];
  onChange: (lines: QuoteLineInput[]) => void;
  period: Period | undefined;
}) {
  return (
    <Flex vertical gap="small">
      {lines.map((line, i) => (
        <Space key={line.productId} wrap>
          <ProductPicker
            label={`Product of line ${i + 1}`}
            value={line.productId}
            onChange={(productId) => {
              if (productId !== undefined && !lines.some((l) => l.productId === productId)) {
                onChange(lines.map((l, j) => (j === i ? { ...l, productId } : l)));
              }
            }}
            width={360}
          />
          <InputNumber
            aria-label={`Quantity of line ${i + 1}`}
            min={1}
            max={maxQuantity}
            precision={0}
            value={line.quantity}
            onChange={(quantity) => {
              if (quantity !== null) {
                onChange(lines.map((l, j) => (j === i ? { ...l, quantity } : l)));
              }
            }}
            style={{ width: 90 }}
          />
          <Button
            aria-label={`Remove line ${i + 1}`}
            icon={<DeleteOutlined />}
            onClick={() => onChange(lines.filter((_, j) => j !== i))}
          />
          {period && <LineAvailability period={period} line={line} />}
        </Space>
      ))}
      {lines.length < maxLines && (
        <ProductPicker
          label="Add a product"
          placeholder="Add a product: search by SKU or name"
          onChange={(productId) => {
            if (productId !== undefined && !lines.some((l) => l.productId === productId)) {
              onChange([...lines, { productId, quantity: 1 }]);
            }
          }}
          width={360}
        />
      )}
    </Flex>
  );
}

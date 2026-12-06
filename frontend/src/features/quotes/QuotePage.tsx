import { DeleteOutlined } from '@ant-design/icons';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Button, Card, Flex, InputNumber, Select, Space, Typography } from 'antd';
import { useSearchParams } from 'react-router';
import { getQuote } from '../../api/endpoints/pricing/pricing';
import type { QuoteRequest } from '../../api/model';
import { useSession } from '../../app/session';
import { addDays, todayAt } from '../availability/availabilityParams';
import { BranchTimeInput } from '../availability/BranchTimeInput';
import { useBranchList } from '../availability/useBranchList';
import { ProductPicker } from '../catalogue/ProductPicker';
import { CustomerPicker } from '../customers/CustomerPicker';
import {
  maxLines,
  maxQuantity,
  readQuoteInputs,
  toQuoteRequest,
  writeQuoteInputs,
  type QuoteInputs,
  type QuoteLineInput,
} from './quoteParams';
import { QuoteResult } from './QuoteResult';

/**
 * Prices products at a branch for a period on its clock, for a customer or none, and shows the
 * working. Everything chosen is kept in the URL, so a quote can be shared. Nothing is saved.
 */
export function QuotePage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const inputs = readQuoteInputs(searchParams);
  const branches = useBranchList();

  const branchId = inputs.branchId ?? me.homeBranchId ?? undefined;
  const branch = branches.find(branchId);
  const tomorrow = branch && addDays(todayAt(branch.timeZoneId), 1);
  const from = inputs.from ?? (tomorrow && `${tomorrow}T08:00`);
  const to = inputs.to ?? (tomorrow && `${tomorrow}T17:00`);
  const endsTooSoon = from !== undefined && to !== undefined && to <= from;
  const current: QuoteInputs = { ...inputs, branchId, from, to };
  const request = toQuoteRequest(current);
  const quote = useQuery({
    queryKey: ['quote', request],
    queryFn: ({ signal }) => getQuote(request as QuoteRequest, { signal }),
    enabled: request !== undefined,
    placeholderData: keepPreviousData,
    meta: { handlesErrors: true },
  });

  const change = (next: Partial<QuoteInputs>, replace = false) =>
    setSearchParams(writeQuoteInputs({ ...current, ...next }), { replace });
  const setLines = (lines: QuoteLineInput[], replace = false) => change({ lines }, replace);
  const lines = current.lines;

  return (
    <Card>
      <Typography.Title level={3}>Quote</Typography.Title>
      <Typography.Paragraph type="secondary">
        Prices from the price list that applies to the branch on the pickup date. Nothing is saved.
      </Typography.Paragraph>
      <Flex gap="middle" wrap align="center" style={{ marginBottom: 8 }}>
        <Select
          aria-label="Branch"
          placeholder="Choose a branch"
          value={branchId}
          options={branches.options}
          onChange={(next: number) => change({ branchId: next })}
          style={{ width: 200 }}
        />
        <Space>
          <BranchTimeInput
            type="datetime-local"
            label="Pickup"
            value={from}
            onChange={(next) => change({ from: next })}
          />
          <Typography.Text>to</Typography.Text>
          <BranchTimeInput
            type="datetime-local"
            label="Return"
            value={to}
            invalid={endsTooSoon}
            onChange={(next) => change({ to: next })}
          />
        </Space>
        <CustomerPicker
          label="Customer"
          placeholder="No customer, so no discount"
          value={current.customerId}
          onChange={(customerId) => change({ customerId })}
          width={320}
        />
      </Flex>
      <Typography.Paragraph type={endsTooSoon ? 'danger' : 'secondary'}>
        {endsTooSoon
          ? 'Return after the pickup.'
          : branch && `Times are on the branch's clock (${branch.timeZoneId}).`}
      </Typography.Paragraph>
      <Flex vertical gap="small" style={{ marginBottom: 24 }}>
        {lines.map((line, i) => (
          <Space key={line.productId} wrap>
            <ProductPicker
              label={`Product of line ${i + 1}`}
              value={line.productId}
              onChange={(productId) => {
                if (productId !== undefined && !lines.some((l) => l.productId === productId)) {
                  setLines(lines.map((l, j) => (j === i ? { ...l, productId } : l)));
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
                  setLines(
                    lines.map((l, j) => (j === i ? { ...l, quantity } : l)),
                    true,
                  );
                }
              }}
              style={{ width: 90 }}
            />
            <Button
              aria-label={`Remove line ${i + 1}`}
              icon={<DeleteOutlined />}
              onClick={() => setLines(lines.filter((_, j) => j !== i))}
            />
          </Space>
        ))}
        {lines.length < maxLines && (
          <ProductPicker
            label="Add a product"
            placeholder="Add a product: search by SKU or name"
            onChange={(productId) => {
              if (productId !== undefined && !lines.some((l) => l.productId === productId)) {
                setLines([...lines, { productId, quantity: 1 }]);
              }
            }}
            width={360}
          />
        )}
      </Flex>
      <QuoteResult
        quote={quote}
        ready={request !== undefined}
        why={branchId === undefined ? 'Choose a branch.' : 'Add a product to see its price.'}
        timeZone={branch?.timeZoneId}
      />
    </Card>
  );
}

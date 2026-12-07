import { useQueryClient } from '@tanstack/react-query';
import { App, Button, Flex, Input, InputNumber, Space, Table, Tag, Typography, theme } from 'antd';
import { useMemo, useState } from 'react';
import {
  getGetPriceListQueryKey,
  useAdjustRates,
  useUpdatePriceRates,
} from '../../api/endpoints/pricing/pricing';
import type { PriceListResponse, PriceListRow } from '../../api/model';
import { isSessionEnded, reportError } from '../../app/errorBus';
import type { ApiError } from '../../app/http';
import { invalidatePriceLists } from './pricingCache';
import {
  checkDraft,
  countChanges,
  draftOf,
  draftsOf,
  isBlank,
  isChanged,
  rateErrorsFrom,
  rateFields,
  rateLabels,
  toRateInput,
  type RateDraft,
  type RateErrors,
  type RateField,
} from './rateDrafts';

const cellNames: Record<RateField, string> = {
  halfDayRate: 'Half-day rate',
  dayRate: 'Day rate',
  weekRate: 'Week rate',
  monthRate: 'Month rate',
  weekendRate: 'Weekend rate',
  longTermRate: 'Long-term rate',
  minimumCharge: 'Minimum charge',
};

/** Only the errors of products that have some. */
function withErrors(entries: [number, RateErrors][]): Record<number, RateErrors> {
  return Object.fromEntries(entries.filter(([, errors]) => Object.keys(errors).length > 0));
}

/**
 * An admin's grid of every product's rates. Changed cells are highlighted until saved. "+x %"
 * sends the selected products' rates to the API, which does the arithmetic; nothing is saved
 * until Save rates, which replaces all of the list's rates with `If-Match`.
 */
export function RateEditor({ list }: { list: PriceListResponse }) {
  const { token } = theme.useToken();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const originals = useMemo(() => draftsOf(list.rows), [list.rows]);
  const [drafts, setDrafts] = useState(originals);
  const [errors, setErrors] = useState<Record<number, RateErrors>>({});
  const [selected, setSelected] = useState<number[]>([]);
  const [percent, setPercent] = useState<number | null>(null);
  const [percentError, setPercentError] = useState<string>();
  const changes = countChanges(drafts, originals);

  /** Field errors go on their cells; anything else is reported. Returns errors on no cell. */
  const showErrors = (error: ApiError, sentProductIds: number[]) => {
    if (error.code !== 'VALIDATION_FAILED') {
      if (!isSessionEnded(error)) {
        reportError(error);
      }

      return {};
    }

    const { cells, other } = rateErrorsFrom(error.fieldErrors, sentProductIds);
    setErrors((current) => ({ ...current, ...cells }));
    const { percent: percentMessages, ...rest } = other;
    setPercentError(percentMessages?.join(' '));
    const leftover = Object.values(rest).flat();
    if (leftover.length > 0) {
      notification.error({
        title: 'Some values were not accepted.',
        description: leftover.join(' '),
      });
    }

    return rest;
  };

  const save = useUpdatePriceRates({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void invalidatePriceLists(queryClient);
        // The new version remounts the editor with the saved rates.
        queryClient.setQueryData(getGetPriceListQueryKey(saved.id), saved);
        notification.success({ title: `Rates of ${saved.name} saved.` });
      },
      onError: (error, { data }) => {
        if (error.code === 'STALE_VERSION') {
          notification.warning({
            title: 'Someone else changed this price list.',
            description: 'The grid now shows their rates. Make your changes again and save.',
          });
          void queryClient.invalidateQueries({ queryKey: getGetPriceListQueryKey(list.id) });
          return;
        }

        showErrors(
          error,
          data.rates.map((rate) => rate.productId),
        );
      },
    },
  });

  const adjust = useAdjustRates({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: ({ rates }) => {
        setDrafts((current) => ({
          ...current,
          ...Object.fromEntries(rates.map((rate) => [rate.productId, draftOf(rate)])),
        }));
        setErrors((current) => {
          const next = { ...current };
          for (const rate of rates) {
            delete next[rate.productId];
          }

          return next;
        });
      },
      onError: (error, { data }) =>
        showErrors(
          error,
          data.rates.map((rate) => rate.productId),
        ),
    },
  });

  const edit = (productId: number, field: RateField, value: string) => {
    setDrafts((current) => ({
      ...current,
      [productId]: { ...(current[productId] as RateDraft), [field]: value },
    }));
    setErrors((current) => {
      const cell = { ...current[productId] };
      delete cell[field];
      return { ...current, [productId]: cell };
    });
  };

  /** The products' drafts, or null after showing what is wrong with them. */
  const checked = (productIds: number[]): RateDraft[] | null => {
    const found = withErrors(productIds.map((id) => [id, checkDraft(drafts[id] as RateDraft)]));
    if (Object.keys(found).length === 0) {
      return productIds.map((id) => drafts[id] as RateDraft);
    }

    setErrors((current) => ({ ...current, ...found }));
    notification.error({
      title: 'Some rates need fixing.',
      description: 'The cells in red say what is wrong.',
    });
    return null;
  };

  const adjustSelected = () => {
    if (percent === null) {
      return;
    }

    // In the grid's order, which is also the order of any field errors.
    const ids = list.rows.map((row) => row.productId).filter((id) => selected.includes(id));
    const rates = checked(ids);
    if (rates !== null) {
      setPercentError(undefined);
      adjust.mutate({
        data: { percent, rates: ids.map((id, i) => toRateInput(id, rates[i] as RateDraft)) },
      });
    }
  };

  const saveAll = () => {
    const ids = list.rows.map((row) => row.productId);
    if (checked(ids) === null) {
      return;
    }

    const priced = ids.filter((id) => !isBlank(drafts[id] as RateDraft));
    save.mutate({
      id: list.id,
      data: { rates: priced.map((id) => toRateInput(id, drafts[id] as RateDraft)) },
      headers: { 'If-Match': `"${list.version}"` },
    });
  };

  const rateColumn = (field: RateField) => ({
    key: field,
    title: rateLabels[field],
    align: 'right' as const,
    render: (_: unknown, row: PriceListRow) => {
      const draft = drafts[row.productId] as RateDraft;
      const changed = isChanged(draft, originals[row.productId] as RateDraft, field);
      const error = errors[row.productId]?.[field];
      return (
        <Flex vertical align="flex-end">
          <Input
            size="small"
            value={draft[field]}
            aria-label={`${cellNames[field]} for ${row.sku}`}
            status={error ? 'error' : undefined}
            aria-invalid={error ? true : undefined}
            className={changed ? 'rate-changed' : undefined}
            onChange={(event) => edit(row.productId, field, event.target.value)}
            style={{
              width: 104,
              textAlign: 'right',
              ...(changed && { background: token.colorWarningBg }),
            }}
          />
          {error && (
            <Typography.Text type="danger" style={{ fontSize: 12, maxWidth: 160 }}>
              {error}
            </Typography.Text>
          )}
        </Flex>
      );
    },
  });

  return (
    <>
      <Typography.Paragraph type="secondary">
        Rates are in {list.currency}, without tax. A weekend rate, at least a day&apos;s, caps a
        hire from Friday 12:00 to Monday 12:00; a long-term rate, at most a month&apos;s, prices
        each 28 days of a hire of 84 days or more. Leave every rate of a product empty to stop
        pricing it. To raise or lower rates by a percentage, select the products first; the server
        rounds each rate to cents. Nothing is saved until Save rates.
      </Typography.Paragraph>
      <Flex
        justify="space-between"
        align="flex-start"
        wrap
        gap="middle"
        style={{ marginBottom: 16 }}
      >
        <Flex vertical gap={4}>
          <Space>
            <InputNumber
              aria-label="Percent"
              placeholder="+x"
              suffix="%"
              value={percent}
              status={percentError ? 'error' : undefined}
              aria-invalid={percentError ? true : undefined}
              onChange={(value) => setPercent(value)}
              style={{ width: 120 }}
            />
            <Button
              disabled={selected.length === 0 || percent === null}
              loading={adjust.isPending}
              onClick={adjustSelected}
            >
              Adjust {selected.length === 0 ? 'selected' : selected.length} products
            </Button>
          </Space>
          {percentError && <Typography.Text type="danger">{percentError}</Typography.Text>}
        </Flex>
        <Space>
          <Typography.Text type="secondary">
            {changes === 0
              ? 'No changes'
              : `${changes} changed ${changes === 1 ? 'rate' : 'rates'}`}
          </Typography.Text>
          <Button
            disabled={changes === 0}
            onClick={() => {
              setDrafts(originals);
              setErrors({});
            }}
          >
            Discard changes
          </Button>
          <Button
            type="primary"
            disabled={changes === 0}
            loading={save.isPending}
            onClick={saveAll}
          >
            Save rates
          </Button>
        </Space>
      </Flex>
      <Table<PriceListRow>
        rowKey="productId"
        size="small"
        dataSource={list.rows}
        pagination={false}
        scroll={{ x: 'max-content' }}
        sticky
        rowSelection={{
          // With seven rates the grid scrolls sideways on a laptop: the box and the SKU stay put.
          fixed: true,
          selectedRowKeys: selected,
          onChange: (keys) => setSelected(keys.map(Number)),
          getCheckboxProps: (row) => ({
            disabled: isBlank(drafts[row.productId] as RateDraft),
            'aria-label': `Select ${row.sku}`,
          }),
        }}
        columns={[
          { key: 'sku', title: 'SKU', dataIndex: 'sku', fixed: 'left' },
          {
            key: 'product',
            title: 'Product',
            render: (_, row) => (
              <>
                {row.productName} {!row.productIsActive && <Tag>Inactive</Tag>}
              </>
            ),
          },
          { key: 'category', title: 'Category', dataIndex: 'categoryName' },
          ...rateFields.map(rateColumn),
        ]}
      />
    </>
  );
}

import { keepPreviousData } from '@tanstack/react-query';
import { Button, Card, Flex, Select, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { useSearchAvailability } from '../../api/endpoints/availability/availability';
import { useListCategories } from '../../api/endpoints/catalogue/catalogue';
import type {
  CategoryTreeNode,
  ProductAvailability,
  SearchAvailabilityParams,
} from '../../api/model';
import { DebouncedSearch } from '../../app/DebouncedSearch';
import { pageSizes } from '../../app/listParams';
import { useSession } from '../../app/session';
import { AvailabilityHeader } from './AvailabilityHeader';
import {
  addDays,
  readAvailabilitySearch,
  toSearchParams,
  todayAt,
  writeAvailabilitySearch,
  type AvailabilitySearch,
} from './availabilityParams';
import { BranchTimeInput } from './BranchTimeInput';
import { FreeCount } from './FreeCount';
import { NearbyBranchesModal } from './NearbyBranchesModal';
import { useBranchList } from './useBranchList';

/** Top-level categories, which include their subcategories, and each subcategory. */
function categoryOptions(categories: CategoryTreeNode[] | undefined) {
  return (categories ?? []).flatMap((top) => [
    { value: top.id, label: top.name },
    ...top.children.map((sub) => ({ value: sub.id, label: `${top.name} / ${sub.name}` })),
  ]);
}

const noSearch: SearchAvailabilityParams = { branchId: 0, from: '', to: '' };

/**
 * What is free at a branch for a period on the branch's clock, product by product. The search
 * starts at the user's home branch, tomorrow from 8 am to 5 pm; everything chosen is kept in the
 * URL. A product with nothing free offers the other branches of the region.
 */
export function AvailabilitySearchPage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const search = readAvailabilitySearch(searchParams);
  const branches = useBranchList();
  const categories = useListCategories();
  const [nearby, setNearby] = useState<ProductAvailability>();

  const branchId = search.branchId ?? me.homeBranchId ?? undefined;
  const branch = branches.find(branchId);
  const tomorrow = branch && addDays(todayAt(branch.timeZoneId), 1);
  const from = search.from ?? (tomorrow && `${tomorrow}T08:00`);
  const to = search.to ?? (tomorrow && `${tomorrow}T17:00`);
  const endsTooSoon = from !== undefined && to !== undefined && to <= from;
  const params = endsTooSoon ? undefined : toSearchParams({ ...search, branchId, from, to });
  const results = useSearchAvailability(params ?? noSearch, {
    query: { enabled: params !== undefined, placeholderData: keepPreviousData },
  });

  /** A new branch, period, category or search starts again at page 1. */
  const change = (next: Partial<AvailabilitySearch>) =>
    setSearchParams(writeAvailabilitySearch({ ...search, branchId, from, to, page: 1, ...next }));

  return (
    <Card>
      <AvailabilityHeader branchId={branchId} />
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
            label="From"
            value={from}
            onChange={(next) => change({ from: next })}
          />
          <Typography.Text>to</Typography.Text>
          <BranchTimeInput
            type="datetime-local"
            label="To"
            value={to}
            invalid={endsTooSoon}
            onChange={(next) => change({ to: next })}
          />
        </Space>
        <Select
          aria-label="Category"
          placeholder="All categories"
          allowClear
          value={search.categoryId}
          options={categoryOptions(categories.data)}
          onChange={(categoryId?: number) => change({ categoryId })}
          style={{ width: 240 }}
        />
        <DebouncedSearch
          value={search.q}
          onSearch={(q) => change({ q })}
          placeholder="SKU or name"
          label="Search products"
          width={200}
        />
      </Flex>
      <Typography.Paragraph type={endsTooSoon ? 'danger' : 'secondary'}>
        {endsTooSoon
          ? 'End after the start.'
          : branch && `Times are on the branch's clock (${branch.timeZoneId}).`}
      </Typography.Paragraph>
      <Table<ProductAvailability>
        rowKey="productId"
        loading={results.isFetching}
        dataSource={params ? results.data?.items : []}
        locale={{
          emptyText: branchId === undefined ? 'Choose a branch.' : 'No products match.',
        }}
        columns={[
          {
            key: 'product',
            title: 'Product',
            render: (_, product) => `${product.sku} ${product.name}`,
          },
          {
            key: 'free',
            title: 'Free',
            render: (_, product) => <FreeCount free={product.free} inService={product.inService} />,
          },
          {
            key: 'actions',
            title: 'Look closer',
            render: (_, product) => {
              const view = `branchId=${branchId}&productId=${product.productId}`;
              return (
                <Space wrap>
                  <Link to={`/availability/calendar?${view}&month=${from?.slice(0, 7)}`}>
                    Calendar
                  </Link>
                  <Link to={`/availability/timeline?${view}&start=${from?.slice(0, 10)}`}>
                    Timeline
                  </Link>
                  {product.free === 0 && (
                    <Button size="small" onClick={() => setNearby(product)}>
                      Check nearby branches
                    </Button>
                  )}
                </Space>
              );
            },
          },
        ]}
        pagination={{
          current: results.data?.page ?? search.page,
          pageSize: results.data?.pageSize ?? search.pageSize,
          total: results.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} products`,
          onChange: (page, pageSize) =>
            setSearchParams(
              writeAvailabilitySearch({
                ...search,
                branchId,
                from,
                to,
                page: pageSize === search.pageSize ? page : 1,
                pageSize,
              }),
            ),
        }}
      />
      {nearby && branchId !== undefined && from !== undefined && to !== undefined && (
        <NearbyBranchesModal
          product={nearby}
          branchId={branchId}
          from={from}
          to={to}
          onClose={() => setNearby(undefined)}
        />
      )}
    </Card>
  );
}

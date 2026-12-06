import { PlusOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import { Button, Card, Flex, Select, Table, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useListAssets } from '../../api/endpoints/catalogue/catalogue';
import type { AssetStatus, AssetSummary } from '../../api/model';
import { DebouncedSearch } from '../../app/DebouncedSearch';
import { pageSizes } from '../../app/listParams';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useBranchOptions } from '../branches/useBranchOptions';
import { ProductPicker } from '../catalogue/ProductPicker';
import {
  readAssetFilters,
  toAssetListParams,
  writeAssetFilters,
  type AssetFilters,
} from './assetFilters';
import { assetStatusOptions } from './assetStatus';
import { AssetStatusTag } from './AssetStatusTag';

/** Every asset, filtered by product, branch, status and a search, all kept in the URL. */
export function AssetListPage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readAssetFilters(searchParams);
  const branchOptions = useBranchOptions();
  const assets = useListAssets(toAssetListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });

  /** A new filter or search starts again at page 1. */
  const change = (next: Partial<AssetFilters>) =>
    setSearchParams(writeAssetFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Assets</Typography.Title>
        {isAdmin(me) && (
          <Link to="/assets/new">
            <Button type="primary" icon={<PlusOutlined />}>
              New asset
            </Button>
          </Link>
        )}
      </Flex>
      <Flex gap="middle" wrap style={{ marginBottom: 16 }}>
        <DebouncedSearch
          value={filters.q}
          onSearch={(q) => change({ q })}
          placeholder="Tag or serial number"
          label="Search assets"
          width={220}
        />
        <ProductPicker
          label="Product"
          placeholder="All products"
          allowClear
          value={filters.productId}
          onChange={(productId) => change({ productId })}
          width={260}
        />
        <Select
          aria-label="Branch"
          placeholder="All branches"
          allowClear
          value={filters.branchId}
          options={branchOptions}
          onChange={(branchId?: number) => change({ branchId })}
          style={{ width: 200 }}
        />
        <Select
          aria-label="Status"
          placeholder="Any status"
          allowClear
          value={filters.status}
          options={assetStatusOptions}
          onChange={(status?: AssetStatus) => change({ status })}
          style={{ width: 160 }}
        />
      </Flex>
      <Table<AssetSummary>
        rowKey="id"
        loading={assets.isFetching}
        dataSource={assets.data?.items}
        locale={{ emptyText: 'No assets match.' }}
        columns={[
          {
            key: 'tag',
            title: 'Tag',
            render: (_, asset) => <Link to={`/assets/${asset.id}`}>{asset.assetTag}</Link>,
          },
          {
            key: 'product',
            title: 'Product',
            render: (_, asset) => `${asset.productSku} ${asset.productName}`,
          },
          { key: 'branch', title: 'Branch', dataIndex: 'branchCode' },
          { key: 'serial', title: 'Serial number', dataIndex: 'serialNumber' },
          {
            key: 'status',
            title: 'Status',
            render: (_, asset) => <AssetStatusTag status={asset.status} />,
          },
        ]}
        pagination={{
          current: assets.data?.page ?? filters.page,
          pageSize: assets.data?.pageSize ?? filters.pageSize,
          total: assets.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} assets`,
          onChange: (page, pageSize) =>
            setSearchParams(
              writeAssetFilters({
                ...filters,
                page: pageSize === filters.pageSize ? page : 1,
                pageSize,
              }),
            ),
        }}
      />
    </Card>
  );
}

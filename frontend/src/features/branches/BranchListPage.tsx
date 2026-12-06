import { PlusOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import { Button, Card, Flex, Input, Select, Table, Tag, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useListBranches } from '../../api/endpoints/branches/branches';
import { useListRegions } from '../../api/endpoints/regions/regions';
import type { BranchSummary } from '../../api/model';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { pageSizes } from '../../app/listParams';
import {
  readBranchFilters,
  toListParams,
  writeBranchFilters,
  type BranchFilters,
} from './branchFilters';

const statusOptions = [
  { value: 'true', label: 'Active' },
  { value: 'false', label: 'Inactive' },
];

/** Every branch, with search, a region filter and paging, all kept in the URL. */
export function BranchListPage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readBranchFilters(searchParams);
  const regions = useListRegions();
  const branches = useListBranches(toListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });

  /** A new search or filter starts again at page 1. */
  const change = (next: Partial<BranchFilters>) =>
    setSearchParams(writeBranchFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Branches</Typography.Title>
        {isAdmin(me) && (
          <Link to="/branches/new">
            <Button type="primary" icon={<PlusOutlined />}>
              New branch
            </Button>
          </Link>
        )}
      </Flex>
      <Flex gap="middle" wrap style={{ marginBottom: 16 }}>
        <Input.Search
          // Remounts when the URL changes, so back and forward show the search they went to.
          key={filters.q}
          defaultValue={filters.q}
          placeholder="Code, name or city"
          aria-label="Search branches"
          allowClear
          onSearch={(q) => change({ q })}
          style={{ width: 280 }}
        />
        <Select
          aria-label="Region"
          placeholder="All regions"
          allowClear
          value={filters.regionId}
          options={regions.data?.map((region) => ({ value: region.id, label: region.name }))}
          onChange={(regionId?: number) => change({ regionId })}
          style={{ width: 200 }}
        />
        <Select
          aria-label="Status"
          placeholder="Any status"
          allowClear
          value={filters.active === undefined ? undefined : String(filters.active)}
          options={statusOptions}
          onChange={(active?: string) =>
            change({ active: active === undefined ? undefined : active === 'true' })
          }
          style={{ width: 160 }}
        />
      </Flex>
      <Table<BranchSummary>
        rowKey="id"
        loading={branches.isFetching}
        dataSource={branches.data?.items}
        locale={{ emptyText: 'No branches match.' }}
        columns={[
          {
            key: 'code',
            title: 'Code',
            render: (_, branch) => <Link to={`/branches/${branch.id}`}>{branch.code}</Link>,
          },
          { key: 'name', title: 'Name', dataIndex: 'name' },
          { key: 'region', title: 'Region', dataIndex: 'regionName' },
          { key: 'city', title: 'City', dataIndex: 'city' },
          { key: 'zone', title: 'Time zone', dataIndex: 'timeZoneId' },
          {
            key: 'status',
            title: 'Status',
            render: (_, branch) =>
              branch.isActive ? <Tag color="green">Active</Tag> : <Tag>Inactive</Tag>,
          },
        ]}
        pagination={{
          current: branches.data?.page ?? filters.page,
          pageSize: branches.data?.pageSize ?? filters.pageSize,
          total: branches.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} branches`,
          onChange: (page, pageSize) =>
            setSearchParams(
              writeBranchFilters({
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

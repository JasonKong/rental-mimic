import { PlusOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import { Button, Card, Flex, Select, Table, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useListTransfers } from '../../api/endpoints/transfers/transfers';
import type { TransferDirection, TransferStatus, TransferSummary } from '../../api/model';
import { pageSizes } from '../../app/listParams';
import { useSession } from '../../app/session';
import { useBranchOptions } from '../branches/useBranchOptions';
import { formatOrderTime } from '../orders/orderFormat';
import { transferStatusOptions } from './transferFormat';
import {
  readTransferFilters,
  toTransferListParams,
  writeTransferFilters,
  type TransferFilters,
} from './transferFilters';
import { TransferStatusTag } from './TransferStatusTag';

const directionOptions: { value: NonNullable<TransferDirection>; label: string }[] = [
  { value: 'Out', label: 'Leaving the branch' },
  { value: 'In', label: 'Coming to the branch' },
];

/**
 * The transfers with either end in the user's scope, latest planned dispatch first, filtered by
 * branch, direction and status, and paged on the server, with all of it kept in the URL. Region
 * managers and admins can plan a new one.
 */
export function TransferListPage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readTransferFilters(searchParams);
  const branchOptions = useBranchOptions();
  const transfers = useListTransfers(toTransferListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });

  /** A new filter starts again at page 1. */
  const change = (next: Partial<TransferFilters>) =>
    setSearchParams(writeTransferFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Transfers</Typography.Title>
        {me.role !== 'Staff' && (
          <Link to="/transfers/new">
            <Button type="primary" icon={<PlusOutlined />}>
              New transfer
            </Button>
          </Link>
        )}
      </Flex>
      <Flex gap="middle" wrap align="center" style={{ marginBottom: 16 }}>
        <Select
          aria-label="Branch"
          placeholder="All branches"
          allowClear
          value={filters.branchId}
          options={branchOptions}
          onChange={(branchId?: number) =>
            change({ branchId, ...(branchId === undefined && { direction: undefined }) })
          }
          style={{ width: 200 }}
        />
        <Select
          aria-label="Direction"
          placeholder="Both ways"
          allowClear
          disabled={filters.branchId === undefined}
          value={filters.direction}
          options={directionOptions}
          onChange={(direction?: NonNullable<TransferDirection>) => change({ direction })}
          style={{ width: 200 }}
        />
        <Select
          aria-label="Status"
          placeholder="Any status"
          allowClear
          value={filters.status}
          options={transferStatusOptions}
          onChange={(status?: TransferStatus) => change({ status })}
          style={{ width: 150 }}
        />
      </Flex>
      <Table<TransferSummary>
        rowKey="id"
        loading={transfers.isFetching}
        dataSource={transfers.data?.items}
        scroll={{ x: 'max-content' }}
        locale={{ emptyText: 'No transfers match.' }}
        onChange={(pagination, _filters, _sorter, { action }) => {
          if (action === 'paginate') {
            const pageSize = pagination.pageSize ?? filters.pageSize;
            setSearchParams(
              writeTransferFilters({
                ...filters,
                page: pageSize === filters.pageSize ? (pagination.current ?? 1) : 1,
                pageSize,
              }),
            );
          }
        }}
        columns={[
          {
            key: 'number',
            title: 'Number',
            render: (_, transfer) => (
              <Link to={`/transfers/${transfer.id}`}>{transfer.number}</Link>
            ),
          },
          {
            key: 'status',
            title: 'Status',
            render: (_, transfer) => <TransferStatusTag status={transfer.status} />,
          },
          { key: 'from', title: 'From', render: (_, transfer) => transfer.from.code },
          { key: 'to', title: 'To', render: (_, transfer) => transfer.to.code },
          {
            key: 'dispatch',
            title: 'Dispatch',
            render: (_, transfer) => formatOrderTime(transfer.dispatchAt),
          },
          {
            key: 'arrival',
            title: 'Arrival',
            render: (_, transfer) => formatOrderTime(transfer.arriveAt),
          },
          { key: 'units', title: 'Units', align: 'right', dataIndex: 'units' },
        ]}
        pagination={{
          current: transfers.data?.page ?? filters.page,
          pageSize: transfers.data?.pageSize ?? filters.pageSize,
          total: transfers.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} ${total === 1 ? 'transfer' : 'transfers'}`,
        }}
      />
    </Card>
  );
}

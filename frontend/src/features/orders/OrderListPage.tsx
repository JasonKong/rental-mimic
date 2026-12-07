import { PlusOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import { Button, Card, Flex, Select, Table, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useListOrders } from '../../api/endpoints/orders/orders';
import type { OrderSource, OrderStatus, OrderSummary } from '../../api/model';
import { DebouncedSearch } from '../../app/DebouncedSearch';
import { pageSizes } from '../../app/listParams';
import { BranchTimeInput } from '../availability/BranchTimeInput';
import { useBranchOptions } from '../branches/useBranchOptions';
import { CustomerPicker } from '../customers/CustomerPicker';
import { formatMoney } from '../quotes/quoteFormat';
import {
  readOrderFilters,
  toOrderListParams,
  writeOrderFilters,
  type OrderFilters,
} from './orderFilters';
import { formatOrderTime } from './orderFormat';
import { orderSourceOptions, orderStatusOptions } from './orderStatus';
import { OrderStatusTag } from './OrderStatusTag';

/**
 * The orders in the user's scope, latest pickup first, filtered by a search, branch, status,
 * where they were placed (M13), customer and pickup dates, and paged on the server, with all of it
 * kept in the URL. An order placed online is tagged so.
 */
export function OrderListPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readOrderFilters(searchParams);
  const branchOptions = useBranchOptions();
  const orders = useListOrders(toOrderListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });

  /** A new search or filter starts again at page 1. */
  const change = (next: Partial<OrderFilters>) =>
    setSearchParams(writeOrderFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Orders</Typography.Title>
        <Link to="/orders/new">
          <Button type="primary" icon={<PlusOutlined />}>
            New order
          </Button>
        </Link>
      </Flex>
      <Flex gap="middle" wrap align="center" style={{ marginBottom: 16 }}>
        <DebouncedSearch
          value={filters.q}
          onSearch={(q) => change({ q })}
          placeholder="Order number or customer"
          label="Search orders"
          width={240}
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
          options={orderStatusOptions}
          onChange={(status?: OrderStatus) => change({ status })}
          style={{ width: 150 }}
        />
        <Select
          aria-label="Placed"
          placeholder="Placed anywhere"
          allowClear
          value={filters.source}
          options={orderSourceOptions}
          onChange={(source?: OrderSource) => change({ source })}
          style={{ width: 160 }}
        />
        <CustomerPicker
          label="Customer"
          placeholder="Any customer"
          value={filters.customerId}
          onChange={(customerId) => change({ customerId })}
          width={260}
        />
        <Flex gap="small" align="center">
          <Typography.Text>Pickup from</Typography.Text>
          <BranchTimeInput
            type="date"
            label="Pickup from"
            value={filters.from}
            onChange={(from) => change({ from })}
            onClear={() => change({ from: undefined })}
          />
          <Typography.Text>to</Typography.Text>
          <BranchTimeInput
            type="date"
            label="Pickup to"
            value={filters.to}
            onChange={(to) => change({ to })}
            onClear={() => change({ to: undefined })}
          />
        </Flex>
      </Flex>
      <Table<OrderSummary>
        rowKey="id"
        loading={orders.isFetching}
        dataSource={orders.data?.items}
        scroll={{ x: 'max-content' }}
        locale={{ emptyText: 'No orders match.' }}
        onChange={(pagination, _filters, _sorter, { action }) => {
          if (action === 'paginate') {
            const pageSize = pagination.pageSize ?? filters.pageSize;
            setSearchParams(
              writeOrderFilters({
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
            render: (_, order) => <Link to={`/orders/${order.id}`}>{order.number}</Link>,
          },
          {
            key: 'status',
            title: 'Status',
            render: (_, order) => <OrderStatusTag order={order} />,
          },
          { key: 'branch', title: 'Branch', dataIndex: 'branchCode' },
          {
            key: 'customer',
            title: 'Customer',
            render: (_, order) => `${order.customerCode} ${order.customerName}`,
          },
          {
            key: 'pickup',
            title: 'Pickup',
            render: (_, order) => formatOrderTime(order.pickupAt),
          },
          {
            key: 'return',
            title: 'Return',
            render: (_, order) => formatOrderTime(order.returnAt),
          },
          {
            key: 'total',
            title: 'Total',
            align: 'right',
            render: (_, order) => formatMoney(order.total),
          },
        ]}
        pagination={{
          current: orders.data?.page ?? filters.page,
          pageSize: orders.data?.pageSize ?? filters.pageSize,
          total: orders.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} ${total === 1 ? 'order' : 'orders'}`,
        }}
      />
    </Card>
  );
}

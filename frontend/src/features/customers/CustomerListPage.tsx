import { PlusOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import { Button, Card, Flex, Select, Table, Tag, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useListCustomers } from '../../api/endpoints/customers/customers';
import type { CustomerSummary, CustomerType } from '../../api/model';
import { DebouncedSearch } from '../../app/DebouncedSearch';
import { formatPercent } from '../../app/format';
import { pageSizes } from '../../app/listParams';
import {
  customerSortFrom,
  customerSortOrderOf,
  readCustomerFilters,
  toCustomerListParams,
  writeCustomerFilters,
  type CustomerFilters,
} from './customerFilters';
import { customerTypeLabels, customerTypeOptions } from './customerRules';

const statusOptions = [
  { value: 'true', label: 'Active' },
  { value: 'false', label: 'Inactive' },
];

/**
 * Every customer, searched, filtered, sorted and paged on the server, with all of it kept in the
 * URL. Customers belong to the whole company, so every signed-in user may add one.
 */
export function CustomerListPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readCustomerFilters(searchParams);
  const customers = useListCustomers(toCustomerListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });

  /** A new search, filter or sort starts again at page 1. */
  const change = (next: Partial<CustomerFilters>) =>
    setSearchParams(writeCustomerFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Customers</Typography.Title>
        <Link to="/customers/new">
          <Button type="primary" icon={<PlusOutlined />}>
            New customer
          </Button>
        </Link>
      </Flex>
      <Flex gap="middle" wrap style={{ marginBottom: 16 }}>
        <DebouncedSearch
          value={filters.q}
          onSearch={(q) => change({ q })}
          placeholder="Code, name, email or phone"
          label="Search customers"
        />
        <Select
          aria-label="Type"
          placeholder="Any type"
          allowClear
          value={filters.type}
          options={customerTypeOptions}
          onChange={(type?: CustomerType) => change({ type })}
          style={{ width: 160 }}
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
      <Table<CustomerSummary>
        rowKey="id"
        loading={customers.isFetching}
        dataSource={customers.data?.items}
        locale={{ emptyText: 'No customers match.' }}
        onChange={(pagination, _filters, sorter, { action }) => {
          if (action === 'sort' && !Array.isArray(sorter)) {
            change({ sort: customerSortFrom(String(sorter.columnKey), sorter.order) });
          } else if (action === 'paginate') {
            const pageSize = pagination.pageSize ?? filters.pageSize;
            setSearchParams(
              writeCustomerFilters({
                ...filters,
                page: pageSize === filters.pageSize ? (pagination.current ?? 1) : 1,
                pageSize,
              }),
            );
          }
        }}
        columns={[
          {
            key: 'code',
            title: 'Code',
            sorter: true,
            sortOrder: customerSortOrderOf(filters.sort, 'code'),
            render: (_, customer) => <Link to={`/customers/${customer.id}`}>{customer.code}</Link>,
          },
          {
            key: 'name',
            title: 'Name',
            dataIndex: 'name',
            sorter: true,
            sortOrder: customerSortOrderOf(filters.sort, 'name'),
          },
          {
            key: 'type',
            title: 'Type',
            render: (_, customer) => customerTypeLabels[customer.type],
          },
          { key: 'email', title: 'Email', render: (_, customer) => customer.email ?? '' },
          { key: 'phone', title: 'Phone', render: (_, customer) => customer.phone ?? '' },
          {
            key: 'discount',
            title: 'Discount',
            align: 'right',
            render: (_, customer) =>
              customer.discountPercent === 0 ? '' : formatPercent(customer.discountPercent),
          },
          {
            key: 'status',
            title: 'Status',
            render: (_, customer) =>
              customer.isActive ? <Tag color="green">Active</Tag> : <Tag>Inactive</Tag>,
          },
        ]}
        pagination={{
          current: customers.data?.page ?? filters.page,
          pageSize: customers.data?.pageSize ?? filters.pageSize,
          total: customers.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} customers`,
        }}
      />
    </Card>
  );
}

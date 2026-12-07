import { PlusOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import { Button, Card, Flex, Select, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { useListUsers } from '../../api/endpoints/users/users';
import type { UserRole, UserSummary } from '../../api/model';
import { DebouncedSearch } from '../../app/DebouncedSearch';
import { ForbiddenPage } from '../../app/ErrorPages';
import { pageSizes } from '../../app/listParams';
import { isAdmin } from '../../app/permissions';
import { roleLabels, useSession } from '../../app/session';
import { NewUserModal } from './NewUserModal';
import {
  readUserFilters,
  toUserListParams,
  writeUserFilters,
  type UserFilters,
} from './userFilters';
import { placeOf, roleOptions } from './userRules';

const statusOptions = [
  { value: 'true', label: 'Active' },
  { value: 'false', label: 'Disabled' },
];

/** Every user, for admins: searched, filtered and paged on the server, with all of it in the URL. */
export function UserListPage() {
  const me = useSession();
  if (!isAdmin(me)) {
    return <ForbiddenPage />;
  }

  return <UserList />;
}

function UserList() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readUserFilters(searchParams);
  const users = useListUsers(toUserListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });
  const [creating, setCreating] = useState(false);

  /** A new search or filter starts again at page 1. */
  const change = (next: Partial<UserFilters>) =>
    setSearchParams(writeUserFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Users</Typography.Title>
        <Button type="primary" icon={<PlusOutlined />} onClick={() => setCreating(true)}>
          New user
        </Button>
      </Flex>
      <Flex gap="middle" wrap style={{ marginBottom: 16 }}>
        <DebouncedSearch
          value={filters.q}
          onSearch={(q) => change({ q })}
          placeholder="Name or email"
          label="Search users"
        />
        <Select
          aria-label="Role"
          placeholder="Any role"
          allowClear
          value={filters.role}
          options={roleOptions}
          onChange={(role?: UserRole) => change({ role })}
          style={{ width: 180 }}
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
      <Table<UserSummary>
        rowKey="id"
        loading={users.isFetching}
        dataSource={users.data?.items}
        locale={{ emptyText: 'No users match.' }}
        onChange={(pagination, _filters, _sorter, { action }) => {
          if (action === 'paginate') {
            const pageSize = pagination.pageSize ?? filters.pageSize;
            setSearchParams(
              writeUserFilters({
                ...filters,
                page: pageSize === filters.pageSize ? (pagination.current ?? 1) : 1,
                pageSize,
              }),
            );
          }
        }}
        columns={[
          {
            key: 'name',
            title: 'Name',
            render: (_, user) => <Link to={`/users/${user.id}`}>{user.displayName}</Link>,
          },
          { key: 'email', title: 'Email', dataIndex: 'email' },
          { key: 'role', title: 'Role', render: (_, user) => roleLabels[user.role] },
          { key: 'place', title: 'Branch or region', render: (_, user) => placeOf(user) },
          {
            key: 'status',
            title: 'Status',
            render: (_, user) => (
              <Flex gap={4} wrap>
                {user.isActive ? <Tag color="green">Active</Tag> : <Tag>Disabled</Tag>}
                {user.twoFactorEnabled && <Tag color="blue">Two-factor</Tag>}
              </Flex>
            ),
          },
        ]}
        pagination={{
          current: users.data?.page ?? filters.page,
          pageSize: users.data?.pageSize ?? filters.pageSize,
          total: users.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} users`,
        }}
      />
      {creating && <NewUserModal onClose={() => setCreating(false)} />}
    </Card>
  );
}

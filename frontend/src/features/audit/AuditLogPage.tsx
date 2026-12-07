import { keepPreviousData } from '@tanstack/react-query';
import { Card, Flex, Select, Table, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useListAuditEntries } from '../../api/endpoints/audit/audit';
import type { AuditEntryResponse, AuditKind } from '../../api/model';
import { ForbiddenPage } from '../../app/ErrorPages';
import { formatLocalInstant } from '../../app/format';
import { pageSizes } from '../../app/listParams';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { BranchTimeInput } from '../availability/BranchTimeInput';
import {
  auditKindLabels,
  auditKindOptions,
  readAuditFilters,
  toAuditListParams,
  writeAuditFilters,
  type AuditFilters,
} from './auditFilters';
import { UserPicker } from './UserPicker';

/** A user the entry names, linked to their page; nobody for a failed sign-in. */
function userLink(id: number | null, name: string | null) {
  return id === null ? '' : <Link to={`/users/${id}`}>{name ?? `User ${id}`}</Link>;
}

/**
 * The audit log, for admins: who changed access and who signed in, newest first, filtered by
 * user, kind and day and paged on the server, with all of it in the URL.
 */
export function AuditLogPage() {
  const me = useSession();
  if (!isAdmin(me)) {
    return <ForbiddenPage />;
  }

  return <AuditLog />;
}

function AuditLog() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readAuditFilters(searchParams);
  const entries = useListAuditEntries(toAuditListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });

  /** A new filter starts again at page 1. */
  const change = (next: Partial<AuditFilters>) =>
    setSearchParams(writeAuditFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Typography.Title level={3}>Audit log</Typography.Title>
      <Typography.Paragraph type="secondary">
        Every change to a user&apos;s access and every sign-in. Entries are never changed or
        removed. Times are in your browser&apos;s time zone.
      </Typography.Paragraph>
      <Flex gap="middle" wrap style={{ marginBottom: 16 }}>
        <UserPicker
          label="User"
          placeholder="Any user"
          value={filters.userId}
          onChange={(userId) => change({ userId })}
          width={260}
        />
        <Select
          aria-label="Kind"
          placeholder="Any kind"
          allowClear
          value={filters.kind}
          options={auditKindOptions}
          onChange={(kind?: AuditKind) => change({ kind })}
          style={{ width: 240 }}
        />
        <Flex gap="small" align="center">
          <Typography.Text>From</Typography.Text>
          <BranchTimeInput
            type="date"
            label="From"
            value={filters.from}
            onChange={(from) => change({ from })}
            onClear={() => change({ from: undefined })}
          />
          <Typography.Text>to</Typography.Text>
          <BranchTimeInput
            type="date"
            label="To"
            value={filters.to}
            onChange={(to) => change({ to })}
            onClear={() => change({ to: undefined })}
          />
        </Flex>
      </Flex>
      <Table<AuditEntryResponse>
        rowKey="id"
        loading={entries.isFetching}
        dataSource={entries.data?.items}
        scroll={{ x: 'max-content' }}
        locale={{ emptyText: 'No entries match.' }}
        onChange={(pagination, _filters, _sorter, { action }) => {
          if (action === 'paginate') {
            const pageSize = pagination.pageSize ?? filters.pageSize;
            setSearchParams(
              writeAuditFilters({
                ...filters,
                page: pageSize === filters.pageSize ? (pagination.current ?? 1) : 1,
                pageSize,
              }),
            );
          }
        }}
        columns={[
          { key: 'at', title: 'When', render: (_, entry) => formatLocalInstant(entry.at) },
          { key: 'kind', title: 'What', render: (_, entry) => auditKindLabels[entry.kind] },
          {
            key: 'actor',
            title: 'By',
            render: (_, entry) => userLink(entry.actorUserId, entry.actorName),
          },
          {
            key: 'subject',
            title: 'User',
            render: (_, entry) => userLink(entry.subjectUserId, entry.subjectName),
          },
          {
            key: 'details',
            title: 'Details',
            // The email and address go under the details, so the five columns fit a 1,400 px window.
            render: (_, entry) => (
              <div style={{ maxWidth: 420, whiteSpace: 'normal' }}>
                {entry.details}
                {(entry.email || entry.ipAddress) && (
                  <Typography.Text type="secondary" style={{ display: 'block', fontSize: 12 }}>
                    {[
                      entry.email && `Email typed: ${entry.email}`,
                      entry.ipAddress && `Address: ${entry.ipAddress}`,
                    ]
                      .filter(Boolean)
                      .join(' · ')}
                  </Typography.Text>
                )}
              </div>
            ),
          },
        ]}
        pagination={{
          current: entries.data?.page ?? filters.page,
          pageSize: entries.data?.pageSize ?? filters.pageSize,
          total: entries.data?.total ?? 0,
          pageSizeOptions: pageSizes,
          showSizeChanger: true,
          showTotal: (total) => `${total} entries`,
        }}
      />
    </Card>
  );
}

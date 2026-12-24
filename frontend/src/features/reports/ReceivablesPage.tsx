import { keepPreviousData } from '@tanstack/react-query';
import { Alert, Card, Flex, Table, Tag, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useGetReceivablesReport } from '../../api/endpoints/reports/reports';
import type { ReceivableRow, ReceivablesCurrencyTotals, RefundDueTotal } from '../../api/model';
import { formatCalendarDate } from '../../app/format';
import { DownloadCsvButton } from './DownloadCsvButton';
import { ReportAccess } from './ReportAccess';
import { ReportFiltersBar } from './ReportFiltersBar';
import { readReportFilters, writeReportFilters, type ReportFilters } from './reportFilters';
import { ageBucketLabels, formatAmount } from './reportFormat';
import { ReportsNav } from './ReportsNav';

const pageSize = 100;

/** Orders that owe money or were written off, and those that are owed money, oldest first. */
export function ReceivablesPage() {
  return (
    <ReportAccess>
      <Receivables />
    </ReportAccess>
  );
}

function Receivables() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readReportFilters(searchParams);
  const report = useGetReceivablesReport(
    { branchId: filters.branchId, page: filters.page },
    { query: { placeholderData: keepPreviousData } },
  );
  const change = (next: Partial<ReportFilters>) =>
    setSearchParams(writeReportFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Reports</Typography.Title>
        <DownloadCsvButton
          path="/api/reports/receivables"
          params={{ branchId: filters.branchId }}
        />
      </Flex>
      <ReportsNav />
      <ReportFiltersBar filters={filters} onChange={change} withBranchOnly />
      {report.isError && (
        <Alert
          type="error"
          message="The report could not be loaded."
          style={{ marginBottom: 16 }}
        />
      )}
      {report.data?.totals.map((totals) => (
        <Totals key={totals.currency} totals={totals} />
      ))}
      <Table<ReceivableRow>
        rowKey="orderId"
        loading={report.isFetching}
        dataSource={report.data?.rows.items}
        scroll={{ x: 'max-content' }}
        locale={{ emptyText: 'Nobody owes anything.' }}
        columns={[
          {
            key: 'order',
            title: 'Order',
            render: (_, row) => <Link to={`/orders/${row.orderId}`}>{row.orderNumber}</Link>,
          },
          {
            key: 'kind',
            title: 'Kind',
            render: (_, row) =>
              row.kind === 'WrittenOff' ? <Tag>Written off</Tag> : <Tag color="orange">Owing</Tag>,
          },
          {
            key: 'customer',
            title: 'Customer',
            render: (_, row) => `${row.customerCode} ${row.customerName}`,
          },
          { key: 'branch', title: 'Branch', dataIndex: 'branchCode' },
          { key: 'since', title: 'Since', render: (_, row) => formatCalendarDate(row.since) },
          { key: 'age', title: 'Age', align: 'right', render: (_, row) => `${row.ageDays} days` },
          {
            key: 'balance',
            title: 'Balance',
            align: 'right',
            render: (_, row) => formatAmount(row.currency, row.balance),
          },
        ]}
        pagination={{
          current: report.data?.rows.page ?? filters.page,
          pageSize,
          total: report.data?.rows.total ?? 0,
          showSizeChanger: false,
          showTotal: (total) => `${total} ${total === 1 ? 'order' : 'orders'}`,
          onChange: (page) => setSearchParams(writeReportFilters({ ...filters, page })),
        }}
      />
      {report.data && report.data.refundsDue.length > 0 && (
        <RefundsDue rows={report.data.refundsDue} totals={report.data.refundTotals} />
      )}
    </Card>
  );
}

/** Closed orders whose credit notes left the branch owing the customer. */
function RefundsDue({ rows, totals }: { rows: ReceivableRow[]; totals: RefundDueTotal[] }) {
  return (
    <section aria-label="Refunds due" style={{ marginTop: 24 }}>
      <Typography.Title level={4}>Refunds due</Typography.Title>
      {totals.map((total) => (
        <Typography.Paragraph key={total.currency}>
          {formatAmount(total.currency, total.amount)} to be given back on {total.orders}{' '}
          {total.orders === 1 ? 'order' : 'orders'}
        </Typography.Paragraph>
      ))}
      <Table<ReceivableRow>
        size="small"
        rowKey="orderId"
        dataSource={rows}
        pagination={false}
        scroll={{ x: 'max-content' }}
        columns={[
          {
            key: 'order',
            title: 'Order',
            render: (_, row) => <Link to={`/orders/${row.orderId}`}>{row.orderNumber}</Link>,
          },
          {
            key: 'customer',
            title: 'Customer',
            render: (_, row) => `${row.customerCode} ${row.customerName}`,
          },
          { key: 'branch', title: 'Branch', dataIndex: 'branchCode' },
          {
            key: 'since',
            title: 'Credited',
            render: (_, row) => formatCalendarDate(row.since),
          },
          {
            key: 'amount',
            title: 'To give back',
            align: 'right',
            render: (_, row) => formatAmount(row.currency, row.balance),
          },
        ]}
      />
    </section>
  );
}

function Totals({ totals }: { totals: ReceivablesCurrencyTotals }) {
  return (
    <section aria-label={`${totals.currency} receivables`} style={{ marginBottom: 24 }}>
      <Typography.Title level={4}>
        {totals.currency}: {formatAmount(totals.currency, totals.balance)} owed on {totals.orders}{' '}
        {totals.orders === 1 ? 'order' : 'orders'}
      </Typography.Title>
      <Table
        size="small"
        rowKey="bucket"
        pagination={false}
        dataSource={totals.buckets}
        columns={[
          { key: 'bucket', title: 'Age', render: (_, row) => ageBucketLabels[row.bucket] },
          { key: 'orders', title: 'Orders', align: 'right', dataIndex: 'orders' },
          {
            key: 'balance',
            title: 'Balance',
            align: 'right',
            render: (_, row) => formatAmount(totals.currency, row.balance),
          },
        ]}
      />
    </section>
  );
}

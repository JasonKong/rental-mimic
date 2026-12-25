import { Alert, Card, Descriptions, Empty, Flex, Table, Typography } from 'antd';
import { useSearchParams } from 'react-router';
import { useGetRevenueReport } from '../../api/endpoints/reports/reports';
import type { RevenueCurrencyBlock, RevenueFigures } from '../../api/model';
import { DownloadCsvButton } from './DownloadCsvButton';
import { ReportAccess } from './ReportAccess';
import { ReportBar } from './ReportBar';
import { ReportFiltersBar } from './ReportFiltersBar';
import {
  periodProblem,
  readReportFilters,
  toReportParams,
  writeReportFilters,
  type ReportFilters,
} from './reportFilters';
import { formatAmount, formatMonth } from './reportFormat';
import { ReportsNav } from './ReportsNav';

/** What was invoiced before tax, by month, branch, category and charge, one block for each currency. */
export function RevenuePage() {
  return (
    <ReportAccess>
      <Revenue />
    </ReportAccess>
  );
}

/** Bars are scaled against the largest row of the table; only their length is worked out here. */
function share(amount: string, rows: { amount: string }[]): number {
  const largest = Math.max(...rows.map((row) => Number(row.amount)));
  return largest > 0 ? (Number(amount) / largest) * 100 : 0;
}

function Revenue() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readReportFilters(searchParams);
  const problem = periodProblem(filters);
  const report = useGetRevenueReport(toReportParams(filters), {
    query: { enabled: problem === undefined },
  });
  const change = (next: Partial<ReportFilters>) =>
    setSearchParams(writeReportFilters({ ...filters, page: 1, ...next }));
  const blocks = report.data?.currencies ?? [];
  const nothing = blocks.every(
    (block) =>
      block.totals.invoices === 0 &&
      block.payments.length === 0 &&
      block.totals.debited === '0.00' &&
      block.totals.credited === '0.00',
  );

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Reports</Typography.Title>
        <DownloadCsvButton
          path="/api/reports/revenue"
          params={toReportParams(filters)}
          disabled={problem !== undefined}
        />
      </Flex>
      <ReportsNav />
      <ReportFiltersBar filters={filters} onChange={change} />
      {problem !== undefined && (
        <Alert type="warning" message={problem} style={{ marginBottom: 16 }} />
      )}
      {report.isError && (
        <Alert
          type="error"
          message="The report could not be loaded."
          style={{ marginBottom: 16 }}
        />
      )}
      {report.data && nothing && <Empty description="Nothing was invoiced in this period." />}
      {report.data &&
        !nothing &&
        blocks.map((block) => <CurrencyBlock key={block.currency} block={block} />)}
    </Card>
  );
}

function figuresColumns(block: RevenueCurrencyBlock) {
  const money =
    (pick: (f: RevenueFigures) => string) => (_: unknown, row: { figures: RevenueFigures }) =>
      formatAmount(block.currency, pick(row.figures));
  return [
    {
      key: 'invoices',
      title: 'Invoices',
      align: 'right' as const,
      render: (_: unknown, row: { figures: RevenueFigures }) => row.figures.invoices,
    },
    { key: 'hire', title: 'Hire', align: 'right' as const, render: money((f) => f.hire) },
    { key: 'charges', title: 'Charges', align: 'right' as const, render: money((f) => f.charges) },
    {
      key: 'debited',
      title: 'Debited',
      align: 'right' as const,
      render: money((f) => f.debited),
    },
    {
      key: 'credited',
      title: 'Credited',
      align: 'right' as const,
      render: money((f) => f.credited),
    },
    { key: 'revenue', title: 'Revenue', align: 'right' as const, render: money((f) => f.revenue) },
    { key: 'tax', title: 'Tax', align: 'right' as const, render: money((f) => f.tax) },
    {
      key: 'writtenOff',
      title: 'Written off',
      align: 'right' as const,
      render: money((f) => f.writtenOff),
    },
  ];
}

function CurrencyBlock({ block }: { block: RevenueCurrencyBlock }) {
  const months = block.months.map((m) => ({
    key: m.month,
    label: formatMonth(m.month),
    figures: m.figures,
  }));
  const branches = block.branches.map((b) => ({
    key: String(b.branchId),
    label: `${b.branchCode} ${b.branchName}`,
    figures: b.figures,
  }));
  const bar =
    (rows: { figures: RevenueFigures }[]) =>
    (_: unknown, row: { figures: RevenueFigures; label: string }) => (
      <ReportBar
        percent={share(
          row.figures.revenue,
          rows.map((r) => ({ amount: r.figures.revenue })),
        )}
        label={`${row.label} revenue ${formatAmount(block.currency, row.figures.revenue)}`}
      />
    );
  return (
    <section aria-label={`${block.currency} revenue`} style={{ marginBottom: 32 }}>
      <Typography.Title level={4}>{block.currency}</Typography.Title>
      <Descriptions size="small" column={7} style={{ marginBottom: 16 }}>
        <Descriptions.Item label="Invoices">{block.totals.invoices}</Descriptions.Item>
        <Descriptions.Item label="Revenue">
          {formatAmount(block.currency, block.totals.revenue)}
        </Descriptions.Item>
        <Descriptions.Item label="Tax">
          {formatAmount(block.currency, block.totals.tax)}
        </Descriptions.Item>
        <Descriptions.Item label="Written off">
          {formatAmount(block.currency, block.totals.writtenOff)}
        </Descriptions.Item>
        <Descriptions.Item label="Charges">
          {formatAmount(block.currency, block.totals.charges)}
        </Descriptions.Item>
        <Descriptions.Item label="Debited">
          {formatAmount(block.currency, block.totals.debited)}
        </Descriptions.Item>
        <Descriptions.Item label="Credited">
          {formatAmount(block.currency, block.totals.credited)}
        </Descriptions.Item>
      </Descriptions>
      {[
        { title: 'By month', first: 'Month', rows: months },
        { title: 'By branch', first: 'Branch', rows: branches },
      ].map(({ title, first, rows }) => (
        <Table
          key={title}
          size="small"
          caption={title}
          rowKey="key"
          pagination={false}
          dataSource={rows}
          style={{ marginBottom: 16 }}
          scroll={{ x: 'max-content' }}
          columns={[
            { key: 'label', title: first, dataIndex: 'label' },
            ...figuresColumns(block),
            { key: 'bar', title: '', render: bar(rows) },
          ]}
        />
      ))}
      <Table
        size="small"
        caption="Hire by category"
        rowKey="category"
        pagination={false}
        dataSource={block.categories}
        style={{ marginBottom: 16 }}
        locale={{ emptyText: 'No hire was invoiced.' }}
        columns={[
          { key: 'category', title: 'Category', dataIndex: 'category' },
          {
            key: 'hire',
            title: 'Hire',
            align: 'right',
            render: (_, row) => formatAmount(block.currency, row.hire),
          },
          {
            key: 'bar',
            title: '',
            render: (_, row) => (
              <ReportBar
                percent={share(
                  row.hire,
                  block.categories.map((c) => ({ amount: c.hire })),
                )}
                label={`${row.category} hire ${formatAmount(block.currency, row.hire)}`}
              />
            ),
          },
        ]}
      />
      <Table
        size="small"
        caption="Charges by type"
        rowKey="type"
        pagination={false}
        dataSource={block.charges}
        style={{ marginBottom: 16 }}
        locale={{ emptyText: 'No charges were invoiced.' }}
        columns={[
          { key: 'type', title: 'Type', dataIndex: 'type' },
          {
            key: 'net',
            title: 'Charges',
            align: 'right',
            render: (_, row) => formatAmount(block.currency, row.net),
          },
        ]}
      />
      <Table
        size="small"
        caption="Money taken at the branch"
        rowKey="method"
        pagination={false}
        dataSource={block.payments}
        locale={{ emptyText: 'Nothing was taken at the branch.' }}
        columns={[
          { key: 'method', title: 'Method', dataIndex: 'method' },
          {
            key: 'taken',
            title: 'Taken',
            align: 'right',
            render: (_, row) => formatAmount(block.currency, row.taken),
          },
          {
            key: 'back',
            title: 'Given back',
            align: 'right',
            render: (_, row) => formatAmount(block.currency, row.givenBack),
          },
        ]}
      />
    </section>
  );
}

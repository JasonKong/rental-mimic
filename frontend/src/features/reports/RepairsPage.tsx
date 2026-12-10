import { keepPreviousData } from '@tanstack/react-query';
import { Alert, Card, Descriptions, Flex, Table, Typography } from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useGetRepairsReport } from '../../api/endpoints/reports/reports';
import type { RepairsRow } from '../../api/model';
import { DownloadCsvButton } from './DownloadCsvButton';
import { ReportAccess } from './ReportAccess';
import { ReportFiltersBar } from './ReportFiltersBar';
import {
  periodProblem,
  readReportFilters,
  toReportParams,
  writeReportFilters,
  type ReportFilters,
} from './reportFilters';
import { formatAmount } from './reportFormat';
import { ReportsNav } from './ReportsNav';

const pageSize = 100;

/** What repairs closed in the period cost, and how much of it the customers' damage charges covered. */
export function RepairsPage() {
  return (
    <ReportAccess>
      <Repairs />
    </ReportAccess>
  );
}

function Repairs() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readReportFilters(searchParams);
  const problem = periodProblem(filters);
  const report = useGetRepairsReport(
    { ...toReportParams(filters), page: filters.page, pageSize },
    { query: { enabled: problem === undefined, placeholderData: keepPreviousData } },
  );
  const change = (next: Partial<ReportFilters>) =>
    setSearchParams(writeReportFilters({ ...filters, page: 1, ...next }));

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Reports</Typography.Title>
        <DownloadCsvButton
          path="/api/reports/repairs"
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
      {report.data && (
        <>
          <Typography.Paragraph type="secondary">
            Repairs closed in this period, before tax. {report.data.openRepairs}{' '}
            {report.data.openRepairs === 1 ? 'repair is' : 'repairs are'} still open and not
            counted. {report.data.openRepairs > 0 && <Link to="/board">Open the branch board</Link>}
          </Typography.Paragraph>
          {report.data.totals.map((block) => (
            <Descriptions
              key={block.currency}
              title={block.currency}
              size="small"
              column={6}
              style={{ marginBottom: 16 }}
            >
              <Descriptions.Item label="Repairs">{block.figures.repairs}</Descriptions.Item>
              <Descriptions.Item label="Retired">{block.figures.retired}</Descriptions.Item>
              <Descriptions.Item label="Days out">{block.figures.daysOut}</Descriptions.Item>
              <Descriptions.Item label="Cost">
                {formatAmount(block.currency, block.figures.cost)}
              </Descriptions.Item>
              <Descriptions.Item label="Charged to customers">
                {formatAmount(block.currency, block.figures.charged)}
              </Descriptions.Item>
              <Descriptions.Item label="Not recovered">
                {formatAmount(block.currency, block.figures.notRecovered)}
              </Descriptions.Item>
            </Descriptions>
          ))}
        </>
      )}
      <Table<RepairsRow>
        rowKey={(row) => `${row.branchId}-${row.productId}`}
        loading={report.isFetching}
        dataSource={report.data?.rows.items}
        scroll={{ x: 'max-content' }}
        locale={{ emptyText: 'No repairs were closed in this period.' }}
        columns={[
          { key: 'branch', title: 'Branch', render: (_, row) => row.branchCode },
          { key: 'product', title: 'Product', render: (_, row) => `${row.sku} ${row.productName}` },
          { key: 'repairs', title: 'Repairs', align: 'right', render: (_, r) => r.figures.repairs },
          { key: 'retired', title: 'Retired', align: 'right', render: (_, r) => r.figures.retired },
          { key: 'days', title: 'Days out', align: 'right', render: (_, r) => r.figures.daysOut },
          {
            key: 'cost',
            title: 'Cost',
            align: 'right',
            render: (_, r) => formatAmount(r.currency, r.figures.cost),
          },
          {
            key: 'charged',
            title: 'Charged',
            align: 'right',
            render: (_, r) => formatAmount(r.currency, r.figures.charged),
          },
          {
            key: 'notRecovered',
            title: 'Not recovered',
            align: 'right',
            render: (_, r) => formatAmount(r.currency, r.figures.notRecovered),
          },
        ]}
        pagination={{
          current: report.data?.rows.page ?? filters.page,
          pageSize,
          total: report.data?.rows.total ?? 0,
          showSizeChanger: false,
          showTotal: (total) => `${total} ${total === 1 ? 'row' : 'rows'}`,
          onChange: (page) => setSearchParams(writeReportFilters({ ...filters, page })),
        }}
      />
    </Card>
  );
}

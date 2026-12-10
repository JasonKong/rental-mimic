import { keepPreviousData } from '@tanstack/react-query';
import { Alert, Card, Descriptions, Flex, Table, Typography } from 'antd';
import { useSearchParams } from 'react-router';
import { useGetUtilisationReport } from '../../api/endpoints/reports/reports';
import type { UtilisationRow } from '../../api/model';
import { formatRate } from '../../app/format';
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
import { unitDays } from './reportFormat';
import { ReportsNav } from './ReportsNav';

const pageSize = 100;

/** How much of the time each product's units were available they were hired, by branch. */
export function UtilisationPage() {
  return (
    <ReportAccess>
      <Utilisation />
    </ReportAccess>
  );
}

function Utilisation() {
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readReportFilters(searchParams);
  const problem = periodProblem(filters);
  const report = useGetUtilisationReport(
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
          path="/api/reports/utilisation"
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
        <Descriptions size="small" column={4} style={{ marginBottom: 16 }}>
          <Descriptions.Item label="Units">{report.data.totals.units}</Descriptions.Item>
          <Descriptions.Item label="Available unit-days">
            {unitDays.format(report.data.totals.availableUnitDays)}
          </Descriptions.Item>
          <Descriptions.Item label="Hired unit-days">
            {unitDays.format(report.data.totals.hiredUnitDays)}
          </Descriptions.Item>
          <Descriptions.Item label="Utilisation">
            {report.data.totals.utilisation === null
              ? 'Not available'
              : formatRate(report.data.totals.utilisation)}
          </Descriptions.Item>
        </Descriptions>
      )}
      <Table<UtilisationRow>
        rowKey={(row) => `${row.branchId}-${row.productId}`}
        loading={report.isFetching}
        dataSource={report.data?.rows.items}
        scroll={{ x: 'max-content' }}
        locale={{ emptyText: 'No units were held at these branches in this period.' }}
        columns={[
          { key: 'branch', title: 'Branch', render: (_, row) => row.branchCode },
          { key: 'product', title: 'Product', render: (_, row) => `${row.sku} ${row.productName}` },
          { key: 'units', title: 'Units', align: 'right', dataIndex: 'units' },
          {
            key: 'available',
            title: 'Available unit-days',
            align: 'right',
            render: (_, row) => unitDays.format(row.availableUnitDays),
          },
          {
            key: 'hired',
            title: 'Hired unit-days',
            align: 'right',
            render: (_, row) => unitDays.format(row.hiredUnitDays),
          },
          {
            key: 'utilisation',
            title: 'Utilisation',
            render: (_, row) =>
              row.utilisation === null ? (
                'Not available'
              ) : (
                <Flex gap="small" align="center">
                  <div style={{ flex: 1 }}>
                    <ReportBar
                      percent={row.utilisation * 100}
                      label={`${row.sku} utilisation ${formatRate(row.utilisation)}`}
                    />
                  </div>
                  <span>{formatRate(row.utilisation)}</span>
                </Flex>
              ),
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

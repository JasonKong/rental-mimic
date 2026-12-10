import { DatePicker, Flex, Select } from 'antd';
import dayjs from 'dayjs';
import { useBranchOptions } from '../branches/useBranchOptions';
import type { ReportFilters } from './reportFilters';

/** The branch and the period of a report; each change starts again at page 1. */
export function ReportFiltersBar({
  filters,
  onChange,
  withBranchOnly = false,
}: {
  filters: ReportFilters;
  onChange: (next: Partial<ReportFilters>) => void;
  /** The receivables report has no period. */
  withBranchOnly?: boolean;
}) {
  const branchOptions = useBranchOptions();
  return (
    <Flex gap="middle" wrap align="center" style={{ marginBottom: 16 }}>
      <Select
        aria-label="Branch"
        placeholder="All branches"
        allowClear
        value={filters.branchId}
        options={branchOptions}
        onChange={(branchId?: number) => onChange({ branchId })}
        style={{ width: 220 }}
      />
      {!withBranchOnly && (
        <>
          <DatePicker
            aria-label="From"
            allowClear={false}
            format="YYYY-MM-DD"
            value={dayjs(filters.from)}
            onChange={(date) => date && onChange({ from: date.format('YYYY-MM-DD') })}
          />
          <DatePicker
            aria-label="To"
            allowClear={false}
            format="YYYY-MM-DD"
            value={dayjs(filters.to)}
            onChange={(date) => date && onChange({ to: date.format('YYYY-MM-DD') })}
          />
        </>
      )}
    </Flex>
  );
}

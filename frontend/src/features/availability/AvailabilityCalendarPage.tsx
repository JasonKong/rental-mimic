import { LeftOutlined, RightOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import { Alert, Button, Card, Empty, Flex, Select, Space, Spin, Typography, theme } from 'antd';
import type { CSSProperties } from 'react';
import { Link, useSearchParams } from 'react-router';
import { useGetAvailabilityCalendar } from '../../api/endpoints/availability/availability';
import type {
  AvailabilityCalendarResponse,
  CalendarDayAvailability,
  GetAvailabilityCalendarParams,
} from '../../api/model';
import { useSession } from '../../app/session';
import { ProductPicker } from '../catalogue/ProductPicker';
import { AvailabilityHeader } from './AvailabilityHeader';
import { formatDate, formatMonth, freeLevel, type FreeLevel } from './availabilityFormat';
import {
  addMonths,
  monthWeeks,
  readCalendarView,
  toCalendarParams,
  todayAt,
  writeCalendarView,
  type CalendarView,
} from './availabilityParams';
import { useBranchList } from './useBranchList';

type DayLevel = FreeLevel | 'closed';

const weekdays = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
const levelLabels: Record<DayLevel, string> = {
  all: 'All free',
  some: 'Some free',
  none: 'None free',
  closed: 'Closed',
};
const noCalendar: GetAvailabilityCalendarParams = { branchId: 0, productId: 0, month: '' };

function useLevelStyles(): Record<DayLevel, CSSProperties> {
  const { token } = theme.useToken();
  const style = (background: string, border: string): CSSProperties => ({
    background,
    border: `1px solid ${border}`,
  });
  return {
    all: style(token.colorSuccessBg, token.colorSuccessBorder),
    some: style(token.colorWarningBg, token.colorWarningBorder),
    none: style(token.colorErrorBg, token.colorErrorBorder),
    closed: style(token.colorFillQuaternary, token.colorBorderSecondary),
  };
}

/**
 * One product at one branch over a month: each day coloured by how many units are free for
 * all of its opening hours. A day opens the timeline from that day.
 */
export function AvailabilityCalendarPage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const view = readCalendarView(searchParams);
  const branches = useBranchList();
  const branchId = view.branchId ?? me.homeBranchId ?? undefined;
  const branch = branches.find(branchId);
  const month = view.month ?? (branch && todayAt(branch.timeZoneId).slice(0, 7));
  const params = month === undefined ? undefined : toCalendarParams({ ...view, branchId }, month);
  const calendar = useGetAvailabilityCalendar(params ?? noCalendar, {
    query: { enabled: params !== undefined, placeholderData: keepPreviousData },
  });

  const change = (next: Partial<CalendarView>) =>
    setSearchParams(writeCalendarView({ ...view, branchId, month, ...next }));

  return (
    <Card>
      <AvailabilityHeader branchId={branchId} productId={view.productId} />
      <Flex gap="middle" wrap align="center" style={{ marginBottom: 16 }}>
        <Select
          aria-label="Branch"
          placeholder="Choose a branch"
          value={branchId}
          options={branches.options}
          onChange={(next: number) => change({ branchId: next })}
          style={{ width: 200 }}
        />
        <ProductPicker
          label="Product"
          placeholder="Choose a product"
          value={view.productId}
          onChange={(productId) => change({ productId })}
          width={280}
        />
        {month !== undefined && (
          <Space>
            <Button
              aria-label="Previous month"
              icon={<LeftOutlined />}
              onClick={() => change({ month: addMonths(month, -1) })}
            />
            <Typography.Text strong style={{ display: 'inline-block', width: 120 }}>
              {formatMonth(month)}
            </Typography.Text>
            <Button
              aria-label="Next month"
              icon={<RightOutlined />}
              onClick={() => change({ month: addMonths(month, 1) })}
            />
          </Space>
        )}
      </Flex>
      {params === undefined || !calendar.data ? (
        <Spin spinning={calendar.isFetching}>
          <Empty
            description={
              branchId === undefined ? 'Choose a branch and a product.' : 'Choose a product.'
            }
          />
        </Spin>
      ) : (
        <Spin spinning={calendar.isFetching}>
          <MonthGrid calendar={calendar.data} timeZone={branch?.timeZoneId} />
        </Spin>
      )}
    </Card>
  );
}

function MonthGrid({
  calendar,
  timeZone,
}: {
  calendar: AvailabilityCalendarResponse;
  timeZone?: string;
}) {
  const styles = useLevelStyles();
  const days = new Map(calendar.days.map((day) => [day.date, day]));
  const levelOf = (day: CalendarDayAvailability | undefined): DayLevel =>
    day?.isOpen && day.free !== null ? freeLevel(day.free, calendar.inService) : 'closed';

  return (
    <>
      {calendar.inService === 0 ? (
        <Alert
          type="warning"
          showIcon
          title="No units of this product are in service at this branch."
          style={{ marginBottom: 16 }}
        />
      ) : (
        <Typography.Paragraph type="secondary">
          {`${calendar.inService} in service. Each day counts the units free for all of its opening hours`}
          {timeZone && ` (${timeZone})`}.
        </Typography.Paragraph>
      )}
      <table
        aria-label={`Availability in ${formatMonth(calendar.month)}`}
        style={{
          width: '100%',
          tableLayout: 'fixed',
          borderCollapse: 'separate',
          borderSpacing: 4,
        }}
      >
        <thead>
          <tr>
            {weekdays.map((weekday) => (
              <th key={weekday} scope="col" style={{ fontWeight: 500, padding: 4 }}>
                {weekday}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {monthWeeks(calendar.month).map((week) => (
            <tr key={week.find((date) => date !== null)}>
              {week.map((date, index) =>
                date === null ? (
                  <td key={index} />
                ) : (
                  <DayCell
                    key={date}
                    date={date}
                    day={days.get(date)}
                    level={levelOf(days.get(date))}
                    calendar={calendar}
                    style={styles[levelOf(days.get(date))]}
                  />
                ),
              )}
            </tr>
          ))}
        </tbody>
      </table>
      <Space wrap style={{ marginTop: 12 }}>
        {(Object.keys(levelLabels) as DayLevel[]).map((level) => (
          <Space key={level} size={4}>
            <span
              aria-hidden
              style={{ ...styles[level], display: 'inline-block', width: 14, height: 14 }}
            />
            <Typography.Text type="secondary">{levelLabels[level]}</Typography.Text>
          </Space>
        ))}
      </Space>
    </>
  );
}

function DayCell({
  date,
  day,
  level,
  calendar,
  style,
}: {
  date: string;
  day: CalendarDayAvailability | undefined;
  level: DayLevel;
  calendar: AvailabilityCalendarResponse;
  style: CSSProperties;
}) {
  const open = day?.isOpen === true && day.free !== null;
  const summary = open
    ? `${day.free} of ${calendar.inService} free`
    : `Closed${day?.closureReason ? `: ${day.closureReason}` : ''}`;
  const hours =
    open && day.opensAt && day.closesAt
      ? `${day.opensAt.slice(0, 5)}–${day.closesAt.slice(0, 5)}`
      : undefined;

  return (
    <td
      aria-label={`${formatDate(date)}: ${summary}`}
      data-availability={level}
      style={{ ...style, borderRadius: 6, padding: 6, height: 76, verticalAlign: 'top' }}
    >
      <Link
        to={`/availability/timeline?branchId=${calendar.branchId}&productId=${calendar.productId}&start=${date}`}
        style={{ display: 'block', color: 'inherit' }}
      >
        <Typography.Text strong>{Number(date.slice(8))}</Typography.Text>
        <br />
        <Typography.Text style={{ fontSize: 12 }}>{summary}</Typography.Text>
        {hours && (
          <>
            <br />
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              {hours}
            </Typography.Text>
          </>
        )}
      </Link>
    </td>
  );
}

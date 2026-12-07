import { LeftOutlined, RightOutlined, ToolOutlined } from '@ant-design/icons';
import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Card,
  Empty,
  Flex,
  Popconfirm,
  Segmented,
  Select,
  Space,
  Spin,
  Typography,
} from 'antd';
import { useState, type CSSProperties, type ReactNode } from 'react';
import { Link, useSearchParams } from 'react-router';
import {
  useGetAvailabilityTimeline,
  useReleaseMaintenanceBlock,
} from '../../api/endpoints/availability/availability';
import type {
  BookingKind,
  GetAvailabilityTimelineParams,
  TimelineBooking,
  TimelineResponse,
} from '../../api/model';
import { formatMinutes } from '../../app/format';
import { canManageBranch } from '../../app/permissions';
import { useSession } from '../../app/session';
import { AssetStatusTag } from '../assets/AssetStatusTag';
import { ProductPicker } from '../catalogue/ProductPicker';
import { AvailabilityHeader } from './AvailabilityHeader';
import { invalidateAvailability } from './availabilityCache';
import {
  bookingKindLabels,
  describeBooking,
  isUntilReceived,
  formatDayOfMonth,
  localMidnight,
} from './availabilityFormat';
import {
  addDays,
  readTimelineView,
  timelineSpans,
  toTimelineParams,
  todayAt,
  writeTimelineView,
  type TimelineSpan,
  type TimelineView,
} from './availabilityParams';
import { BranchTimeInput } from './BranchTimeInput';
import { MaintenanceModal } from './MaintenanceModal';
import { useBranchList } from './useBranchList';

const noTimeline: GetAvailabilityTimelineParams = { branchId: 0, productId: 0, from: '', to: '' };

const kindColors: Record<BookingKind, { fill: string; edge: string }> = {
  Hold: { fill: '#bae0ff', edge: '#4096ff' },
  Order: { fill: '#d9f7be', edge: '#73d13d' },
  Maintenance: { fill: '#ffe7ba', edge: '#ffa940' },
  Transfer: { fill: '#efdbff', edge: '#9254de' },
};

const labelWidth = 150;
const rowHeight = 34;
/** Narrower than this, a day is hard to read: the timeline scrolls sideways instead. */
const dayMinWidth = 90;

/**
 * One product at one branch over one or two weeks: a row per asset that is not retired and a bar
 * per live booking, with the turnaround after it shaded. Managers of the branch can block assets
 * for maintenance and remove a block.
 */
export function TimelinePage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const view = readTimelineView(searchParams);
  const branches = useBranchList();
  const branchId = view.branchId ?? me.homeBranchId ?? undefined;
  const branch = branches.find(branchId);
  const start = view.start ?? (branch && todayAt(branch.timeZoneId));
  const params = start === undefined ? undefined : toTimelineParams({ ...view, branchId }, start);
  const timeline = useGetAvailabilityTimeline(params ?? noTimeline, {
    query: { enabled: params !== undefined, placeholderData: keepPreviousData },
  });
  const [blocking, setBlocking] = useState(false);
  const canManage = branch !== undefined && canManageBranch(me, branch);

  const change = (next: Partial<TimelineView>) =>
    setSearchParams(writeTimelineView({ ...view, branchId, start, ...next }));

  return (
    <Card>
      <AvailabilityHeader branchId={branchId} productId={view.productId} />
      <Flex gap="middle" wrap align="center" justify="space-between" style={{ marginBottom: 16 }}>
        <Flex gap="middle" wrap align="center">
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
          {start !== undefined && (
            <Space>
              <Button
                aria-label="Earlier"
                icon={<LeftOutlined />}
                onClick={() => change({ start: addDays(start, -view.days) })}
              />
              <BranchTimeInput
                type="date"
                label="First day"
                value={start}
                onChange={(next) => change({ start: next })}
              />
              <Button
                aria-label="Later"
                icon={<RightOutlined />}
                onClick={() => change({ start: addDays(start, view.days) })}
              />
              <Segmented<TimelineSpan>
                aria-label="Span"
                options={timelineSpans.map((days) => ({
                  value: days,
                  label: days === 7 ? '1 week' : '2 weeks',
                }))}
                value={view.days}
                onChange={(days) => change({ days })}
              />
            </Space>
          )}
        </Flex>
        {canManage && timeline.data && timeline.data.assets.length > 0 && (
          <Button icon={<ToolOutlined />} onClick={() => setBlocking(true)}>
            Block for maintenance
          </Button>
        )}
      </Flex>
      {params === undefined || !timeline.data || !branch ? (
        <Spin spinning={timeline.isFetching}>
          <Empty
            description={
              branchId === undefined ? 'Choose a branch and a product.' : 'Choose a product.'
            }
          />
        </Spin>
      ) : (
        <Spin spinning={timeline.isFetching}>
          <TimelineGrid
            timeline={timeline.data}
            timeZone={branch.timeZoneId}
            canManage={canManage}
          />
        </Spin>
      )}
      {blocking && timeline.data && branch && start !== undefined && (
        <MaintenanceModal
          assets={timeline.data.assets}
          start={start}
          timeZone={branch.timeZoneId}
          onClose={() => setBlocking(false)}
        />
      )}
    </Card>
  );
}

function TimelineGrid({
  timeline,
  timeZone,
  canManage,
}: {
  timeline: TimelineResponse;
  timeZone: string;
  canManage: boolean;
}) {
  const rangeStart = Date.parse(timeline.from);
  const rangeEnd = Date.parse(timeline.to);
  /** Where an instant falls across the period, from 0 to 100. */
  const at = (instant: number) =>
    ((Math.min(Math.max(instant, rangeStart), rangeEnd) - rangeStart) / (rangeEnd - rangeStart)) *
    100;
  const days: { date: string; left: number; width: number }[] = [];
  for (
    let date = timeline.from.slice(0, 10);
    date < timeline.to.slice(0, 10);
    date = addDays(date, 1)
  ) {
    const left = at(localMidnight(date, timeZone));
    days.push({ date, left, width: at(localMidnight(addDays(date, 1), timeZone)) - left });
  }

  const dayLines: CSSProperties = {
    position: 'absolute',
    inset: 0,
    pointerEvents: 'none',
  };
  const lines = (
    <div aria-hidden style={dayLines}>
      {days.map((day) => (
        <div
          key={day.date}
          style={{
            position: 'absolute',
            top: 0,
            bottom: 0,
            left: `${day.left}%`,
            width: `${day.width}%`,
            borderLeft: '1px solid #f0f0f0',
            background: isWeekend(day.date) ? '#fafafa' : undefined,
          }}
        />
      ))}
    </div>
  );

  return (
    <>
      <Typography.Paragraph type="secondary">
        {`Times are on the branch's clock (${timeZone}). Turnaround after each hire: ${formatMinutes(timeline.turnaroundMinutes).toLowerCase()}.`}
      </Typography.Paragraph>
      {timeline.assets.length === 0 ? (
        <Empty description="This branch has no units of this product." />
      ) : (
        <div style={{ overflowX: 'auto' }}>
          <div
            role="table"
            aria-label="Bookings by asset"
            style={{ minWidth: labelWidth + days.length * dayMinWidth }}
          >
            <div role="row" style={{ display: 'flex' }}>
              <div role="columnheader" style={{ width: labelWidth, flex: 'none' }}>
                Asset
              </div>
              <div style={{ position: 'relative', flex: 1, height: 24 }}>
                {days.map((day) => (
                  <div
                    key={day.date}
                    role="columnheader"
                    style={{
                      position: 'absolute',
                      left: `${day.left}%`,
                      width: `${day.width}%`,
                      fontSize: 12,
                      textAlign: 'center',
                      whiteSpace: 'nowrap',
                      overflow: 'hidden',
                    }}
                  >
                    {formatDayOfMonth(day.date)}
                  </div>
                ))}
              </div>
            </div>
            {timeline.assets.map((asset) => (
              <div
                key={asset.assetId}
                role="row"
                aria-label={asset.assetTag}
                style={{ display: 'flex', borderTop: '1px solid #f0f0f0' }}
              >
                <div
                  role="rowheader"
                  style={{ width: labelWidth, flex: 'none', padding: '6px 8px 6px 0' }}
                >
                  <Link to={`/assets/${asset.assetId}`}>{asset.assetTag}</Link>
                  {asset.status !== 'InService' && (
                    <>
                      {' '}
                      <AssetStatusTag status={asset.status} />
                    </>
                  )}
                </div>
                <div role="cell" style={{ position: 'relative', flex: 1, height: rowHeight }}>
                  {lines}
                  {asset.bookings.map((booking) => (
                    <BookingBar
                      key={booking.id}
                      booking={booking}
                      at={at}
                      timeZone={timeZone}
                      canRemove={canManage && booking.kind === 'Maintenance'}
                    />
                  ))}
                </div>
              </div>
            ))}
          </div>
        </div>
      )}
      <Space wrap style={{ marginTop: 12 }}>
        {(Object.keys(kindColors) as BookingKind[]).map((kind) => (
          <Space key={kind} size={4}>
            <span aria-hidden style={{ ...swatch, background: kindColors[kind].fill }} />
            <Typography.Text type="secondary">{bookingKindLabels[kind]}</Typography.Text>
          </Space>
        ))}
        <Space size={4}>
          <span aria-hidden style={{ ...swatch, background: turnaroundFill('#8c8c8c') }} />
          <Typography.Text type="secondary">Turnaround</Typography.Text>
        </Space>
      </Space>
    </>
  );
}

const swatch: CSSProperties = { display: 'inline-block', width: 14, height: 14, borderRadius: 3 };

function turnaroundFill(edge: string): string {
  return `repeating-linear-gradient(135deg, ${edge}55 0 3px, transparent 3px 7px)`;
}

function isWeekend(date: string): boolean {
  const day = new Date(`${date}T00:00:00Z`).getUTCDay();
  return day === 0 || day === 6;
}

function BookingBar({
  booking,
  at,
  timeZone,
  canRemove,
}: {
  booking: TimelineBooking;
  at: (instant: number) => number;
  timeZone: string;
  canRemove: boolean;
}) {
  const left = at(Date.parse(booking.startAt));
  const right = at(Date.parse(booking.blockedUntil));
  // A transfer on its way is booked to the edge of the range, not in turnaround after its arrival.
  const end = isUntilReceived(booking) ? right : at(Date.parse(booking.endAt));
  if (right <= left) {
    return null;
  }

  const colors = kindColors[booking.kind];
  const label = describeBooking(booking, timeZone);
  const bookedShare = ((end - left) / (right - left)) * 100;
  const style: CSSProperties = {
    position: 'absolute',
    top: 5,
    bottom: 5,
    left: `${left}%`,
    width: `${right - left}%`,
    minWidth: 3,
    display: 'flex',
    padding: 0,
    border: 'none',
    background: 'none',
    font: 'inherit',
    cursor: canRemove ? 'pointer' : 'default',
  };
  const body = (
    <>
      {bookedShare > 0 && (
        <span
          style={{
            width: `${bookedShare}%`,
            background: colors.fill,
            border: `1px solid ${colors.edge}`,
            borderRadius: 4,
            fontSize: 12,
            lineHeight: '22px',
            padding: '0 4px',
            overflow: 'hidden',
            whiteSpace: 'nowrap',
            textOverflow: 'ellipsis',
            textAlign: 'left',
          }}
        >
          {(booking.kind === 'Maintenance' || booking.kind === 'Transfer') && booking.note
            ? booking.note
            : bookingKindLabels[booking.kind]}
        </span>
      )}
      {bookedShare < 100 && (
        <span style={{ flex: 1, background: turnaroundFill(colors.edge), borderRadius: 4 }} />
      )}
    </>
  );

  return canRemove ? (
    <RemoveMaintenance groupId={booking.groupId}>
      <button type="button" aria-label={label} title={label} style={style}>
        {body}
      </button>
    </RemoveMaintenance>
  ) : (
    <div role="img" aria-label={label} title={label} style={style}>
      {body}
    </div>
  );
}

function RemoveMaintenance({ groupId, children }: { groupId: string; children: ReactNode }) {
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const release = useReleaseMaintenanceBlock({
    mutation: {
      onSuccess: () => {
        void invalidateAvailability(queryClient);
        notification.success({ title: 'The maintenance block is removed.' });
      },
    },
  });

  return (
    <Popconfirm
      title="Remove this maintenance block?"
      description="Every asset in the block is freed."
      okText="Remove"
      cancelText="Keep"
      okButtonProps={{ loading: release.isPending }}
      onConfirm={() => release.mutate({ groupId })}
    >
      {children}
    </Popconfirm>
  );
}

import { LeftOutlined, ReloadOutlined, RightOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import {
  Button,
  Card,
  Empty,
  Flex,
  Select,
  Skeleton,
  Space,
  Table,
  Tag,
  Tooltip,
  Typography,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import type { ReactNode } from 'react';
import { Link, useSearchParams } from 'react-router';
import { useListServiceDue } from '../../api/endpoints/availability/availability';
import { useListBranchRepairs } from '../../api/endpoints/catalogue/catalogue';
import { useGetBranchBoard } from '../../api/endpoints/orders/orders';
import type { BoardConflict, BoardOrder, BoardTransfer } from '../../api/model';
import { ErrorResult } from '../../app/ErrorPages';
import { formatCalendarDate } from '../../app/format';
import { canWorkAt } from '../../app/permissions';
import { useSession } from '../../app/session';
import { AssetStatusTag } from '../assets/AssetStatusTag';
import { bookingKindLabels, formatDate } from '../availability/availabilityFormat';
import { addDays, todayAt } from '../availability/availabilityParams';
import { BranchTimeInput } from '../availability/BranchTimeInput';
import { useBranchList } from '../availability/useBranchList';
import { formatOrderClock, formatOrderTime } from '../orders/orderFormat';
import { formatMoney } from '../quotes/quoteFormat';
import { boardRefreshMs, conflictLabels } from './boardFormat';
import { readBoardView, writeBoardView, type BoardView } from './boardParams';
import type { LiveState } from './boardConnection';
import { useLiveBoard } from './useLiveBoard';

/**
 * A branch's day: the pickups and returns due on the date, the transfers to dispatch on it or
 * before, and, as of now, overdue orders, units in conflict, transfers on their way to the branch
 * and quotes about to expire. Each row links to its order or transfer. The branch and the
 * date are in the URL; without a date the board is for today at the branch. It is read again
 * every minute, and when the board hub says the branch's orders, bookings or transfers changed.
 */
export function BranchBoardPage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const view = readBoardView(searchParams);
  const branches = useBranchList();
  const workable = branches.items.filter((branch) => canWorkAt(me, branch));
  const branchId = view.branchId ?? me.homeBranchId ?? workable[0]?.id;
  const branch = branches.find(branchId);
  const today = branch && todayAt(branch.timeZoneId);
  const date = view.date ?? today;
  const board = useGetBranchBoard(branchId ?? 0, view.date ? { date: view.date } : undefined, {
    query: {
      enabled: branchId !== undefined,
      refetchInterval: boardRefreshMs,
      placeholderData: keepPreviousData,
      meta: { handlesErrors: true },
    },
  });
  const serviceDue = useListServiceDue(
    branchId ?? 0,
    { within: 0 },
    { query: { enabled: branchId !== undefined, meta: { handlesErrors: true } } },
  );
  const repairs = useListBranchRepairs(
    branchId ?? 0,
    { status: 'Open', pageSize: 1 },
    { query: { enabled: branchId !== undefined, meta: { handlesErrors: true } } },
  );
  const live = useLiveBoard(branchId, () => void board.refetch());

  // Today is kept out of the URL, so a bookmarked board moves on with the days.
  const change = (next: Partial<BoardView>) => {
    const merged = { ...view, branchId, ...next };
    setSearchParams(
      writeBoardView({ ...merged, date: merged.date === today ? undefined : merged.date }),
    );
  };

  // A branch the address names but the user cannot choose is shown by name, not offered.
  const options: { value: number; label: string; disabled?: boolean }[] = workable.map((b) => ({
    value: b.id,
    label: `${b.code} ${b.name}`,
  }));
  if (branch && !workable.includes(branch)) {
    options.push({ value: branch.id, label: `${branch.code} ${branch.name}`, disabled: true });
  }

  const data = board.data;
  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap="middle">
        <Typography.Title level={3}>Branch board</Typography.Title>
        {data && (
          <Space wrap>
            <LiveTag state={live} />
            <Typography.Text type="secondary">
              As of {formatOrderTime(data.at)} at the branch. Refreshes every minute.
            </Typography.Text>
            <Button
              icon={<ReloadOutlined />}
              loading={board.isFetching}
              onClick={() => void board.refetch()}
            >
              Refresh
            </Button>
          </Space>
        )}
      </Flex>
      <Flex gap="middle" wrap align="center" style={{ marginBottom: 16 }}>
        <Select
          aria-label="Branch"
          placeholder="Choose a branch"
          value={branch?.id}
          options={options}
          onChange={(next: number) => change({ branchId: next })}
          style={{ width: 220 }}
        />
        {date !== undefined && (
          <Space>
            <Button
              aria-label="Day before"
              icon={<LeftOutlined />}
              onClick={() => change({ date: addDays(date, -1) })}
            />
            <BranchTimeInput
              type="date"
              label="Date"
              value={date}
              onChange={(next) => change({ date: next })}
            />
            <Button
              aria-label="Day after"
              icon={<RightOutlined />}
              onClick={() => change({ date: addDays(date, 1) })}
            />
            <Button disabled={view.date === undefined} onClick={() => change({ date: undefined })}>
              Today
            </Button>
          </Space>
        )}
      </Flex>
      {branchId === undefined ? (
        <Empty description="Choose a branch to see its board." />
      ) : board.isError ? (
        <ErrorResult error={board.error} />
      ) : !data ? (
        <Skeleton active />
      ) : (
        <>
          <Typography.Paragraph strong>
            {data.branch.code} {data.branch.name}, {formatDate(data.date)}
            {data.date === today && ' (today)'}
          </Typography.Paragraph>
          <BoardSection
            title="Pickups"
            count={data.pickups.length}
            detail="Reserved orders to go out on this day."
          >
            <OrderTable
              orders={data.pickups}
              empty="No pickups on this day."
              columns={[
                timeColumn('Pickup', (order) => formatOrderClock(order.pickupAt)),
                orderColumn,
                customerColumn,
                unitsColumn,
                timeColumn('Return', (order) => formatOrderTime(order.returnAt)),
                totalColumn,
              ]}
            />
          </BoardSection>
          <BoardSection
            title="Returns"
            count={data.returns.length}
            detail="Orders on rent due back on this day."
          >
            <OrderTable
              orders={data.returns}
              empty="No returns due on this day."
              columns={[
                timeColumn('Due back', (order) => formatOrderClock(order.returnAt)),
                orderColumn,
                customerColumn,
                unitsColumn,
                totalColumn,
              ]}
            />
          </BoardSection>
          <BoardSection
            title="Overdue"
            count={data.overdue.length}
            detail="Orders still on rent after their return time, as of now."
          >
            <OrderTable
              orders={data.overdue}
              empty="Nothing is overdue."
              columns={[
                timeColumn('Was due back', (order) => formatOrderTime(order.returnAt)),
                orderColumn,
                customerColumn,
                unitsColumn,
                totalColumn,
              ]}
            />
          </BoardSection>
          <BoardSection
            title="Conflicts"
            count={data.conflicts.length}
            detail="Units that need attention before their next order, as of now."
          >
            <ConflictTable conflicts={data.conflicts} />
          </BoardSection>
          <BoardSection
            title="Transfers to dispatch"
            count={data.transfersToDispatch.length}
            detail="Requested transfers leaving the branch on this day or before."
          >
            <TransferTable
              transfers={data.transfersToDispatch}
              empty="No transfers to dispatch."
              other="To"
              time={{ title: 'Dispatch', show: (t) => formatOrderTime(t.dispatchAt) }}
            />
          </BoardSection>
          <BoardSection
            title="Transfers in transit"
            count={data.transfersInTransit.length}
            detail="Transfers on their way to the branch, as of now: receive them when they arrive."
          >
            <TransferTable
              transfers={data.transfersInTransit}
              empty="Nothing is on its way."
              other="From"
              time={{ title: 'Due', show: (t) => formatOrderTime(t.arriveAt) }}
            />
          </BoardSection>
          <BoardSection
            title="Service due"
            count={serviceDue.data?.length ?? 0}
            detail="Units due for service now or overdue, as of now."
          >
            {serviceDue.data && serviceDue.data.length > 0 ? (
              <Link to={`/branches/${branchId}?tab=service`}>
                {serviceDue.data.length} {serviceDue.data.length === 1 ? 'unit is' : 'units are'}{' '}
                due for service
              </Link>
            ) : (
              <Typography.Text type="secondary">No units are due for service.</Typography.Text>
            )}
          </BoardSection>
          <BoardSection
            title="Repairs"
            count={repairs.data?.total ?? 0}
            detail="Units under repair, as of now."
          >
            {repairs.data && repairs.data.total > 0 ? (
              <Link to={`/branches/${branchId}?tab=repairs`}>
                {repairs.data.total} {repairs.data.total === 1 ? 'unit is' : 'units are'} under
                repair
              </Link>
            ) : (
              <Typography.Text type="secondary">No units are under repair.</Typography.Text>
            )}
          </BoardSection>
          <BoardSection
            title="Expiring quotes"
            count={data.expiringQuotes.length}
            detail="Quotes whose last valid day is this day or one of the next two."
          >
            <OrderTable
              orders={data.expiringQuotes}
              empty="No quotes expire in these three days."
              columns={[
                {
                  key: 'validUntil',
                  title: 'Valid until',
                  render: (_, order) => formatCalendarDate(order.quoteValidUntil),
                },
                orderColumn,
                customerColumn,
                timeColumn('Pickup', (order) => formatOrderTime(order.pickupAt)),
                totalColumn,
              ]}
            />
          </BoardSection>
        </>
      )}
    </Card>
  );
}

function BoardSection({
  title,
  count,
  detail,
  children,
}: {
  title: string;
  count: number;
  detail: string;
  children: ReactNode;
}) {
  return (
    <section aria-label={title} style={{ marginBottom: 24 }}>
      <Typography.Title level={4} style={{ marginBottom: 0 }}>
        {title} ({count})
      </Typography.Title>
      <Typography.Paragraph type="secondary">{detail}</Typography.Paragraph>
      {children}
    </section>
  );
}

function timeColumn(
  title: string,
  show: (order: BoardOrder) => string,
): ColumnsType<BoardOrder>[number] {
  return { key: title, title, render: (_, order) => show(order) };
}

/** The order, tagged when the customer placed it online (M13). */
const orderColumn: ColumnsType<BoardOrder>[number] = {
  key: 'order',
  title: 'Order',
  render: (_, order) => (
    <>
      <Link to={`/orders/${order.id}`}>{order.number}</Link>
      {order.source === 'Online' && (
        <Tag color="geekblue" style={{ marginInlineStart: 8 }}>
          Online
        </Tag>
      )}
    </>
  ),
};

const customerColumn: ColumnsType<BoardOrder>[number] = {
  key: 'customer',
  title: 'Customer',
  render: (_, order) => (
    <Link to={`/customers/${order.customerId}`}>
      {order.customerCode} {order.customerName}
    </Link>
  ),
};

const unitsColumn: ColumnsType<BoardOrder>[number] = {
  key: 'units',
  title: 'Units',
  render: (_, order) => order.units.join(', '),
};

const totalColumn: ColumnsType<BoardOrder>[number] = {
  key: 'total',
  title: 'Total',
  align: 'right',
  render: (_, order) => formatMoney(order.total),
};

function OrderTable({
  orders,
  columns,
  empty,
}: {
  orders: BoardOrder[];
  columns: ColumnsType<BoardOrder>;
  empty: string;
}) {
  return (
    <Table<BoardOrder>
      rowKey="id"
      size="small"
      pagination={false}
      dataSource={orders}
      columns={columns}
      locale={{ emptyText: empty }}
      scroll={{ x: 'max-content' }}
    />
  );
}

function ConflictTable({ conflicts }: { conflicts: BoardConflict[] }) {
  return (
    <Table<BoardConflict>
      rowKey={(conflict) => `${conflict.kind}-${conflict.assetId}-${conflict.orderId}`}
      size="small"
      pagination={false}
      dataSource={conflicts}
      locale={{ emptyText: 'No conflicts.' }}
      scroll={{ x: 'max-content' }}
      columns={[
        {
          key: 'unit',
          title: 'Unit',
          render: (_, conflict) => (
            <Space>
              <Link to={`/assets/${conflict.assetId}`}>{conflict.assetTag}</Link>
              <AssetStatusTag status={conflict.assetStatus} />
            </Space>
          ),
        },
        {
          key: 'problem',
          title: 'Problem',
          render: (_, conflict) => (
            <>
              <Typography.Text strong>{conflictLabels[conflict.kind].title}</Typography.Text>
              <br />
              <Typography.Text type="secondary">
                {conflictLabels[conflict.kind].detail}
              </Typography.Text>
            </>
          ),
        },
        {
          key: 'order',
          title: 'Order',
          render: (_, conflict) => (
            <Link to={`/orders/${conflict.orderId}`}>{conflict.orderNumber}</Link>
          ),
        },
        {
          key: 'next',
          title: 'Runs into',
          render: (_, { next }) =>
            !next ? (
              '—'
            ) : (
              <>
                {next.orderId !== null ? (
                  <Link to={`/orders/${next.orderId}`}>{next.orderNumber}</Link>
                ) : (
                  bookingKindLabels[next.kind]
                )}{' '}
                from {formatOrderTime(next.startAt)}
              </>
            ),
        },
      ]}
    />
  );
}

function TransferTable({
  transfers,
  empty,
  other,
  time,
}: {
  transfers: BoardTransfer[];
  empty: string;
  /** The branch at the other end: where they go, or where they come from. */
  other: 'To' | 'From';
  time: { title: string; show: (transfer: BoardTransfer) => string };
}) {
  return (
    <Table<BoardTransfer>
      rowKey="id"
      size="small"
      pagination={false}
      dataSource={transfers}
      locale={{ emptyText: empty }}
      scroll={{ x: 'max-content' }}
      columns={[
        { key: 'time', title: time.title, render: (_, transfer) => time.show(transfer) },
        {
          key: 'transfer',
          title: 'Transfer',
          render: (_, transfer) => <Link to={`/transfers/${transfer.id}`}>{transfer.number}</Link>,
        },
        {
          key: 'other',
          title: other,
          render: (_, transfer) =>
            other === 'To'
              ? `${transfer.toCode} ${transfer.toName}`
              : `${transfer.fromCode} ${transfer.fromName}`,
        },
        { key: 'units', title: 'Units', render: (_, transfer) => transfer.units.join(', ') },
      ]}
    />
  );
}

/** Whether changes show as they happen. Without the hub the board still reads itself every minute. */
function LiveTag({ state }: { state: LiveState }) {
  return state === 'live' ? (
    <Tooltip title="Changes at the branch show as they happen.">
      <Tag color="success">Live</Tag>
    </Tooltip>
  ) : (
    <Tooltip
      title={state === 'connecting' ? 'Connecting…' : 'Changes show when the board next refreshes.'}
    >
      <Tag>Not live</Tag>
    </Tooltip>
  );
}

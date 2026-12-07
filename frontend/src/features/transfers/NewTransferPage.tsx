import { CloseOutlined } from '@ant-design/icons';
import { useQueryClient } from '@tanstack/react-query';
import {
  Alert,
  App,
  Button,
  Card,
  Checkbox,
  Flex,
  Form,
  Input,
  Select,
  Space,
  Spin,
  Table,
  Tag,
  Typography,
} from 'antd';
import { useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { useGetBranchCalendar } from '../../api/endpoints/branches/branches';
import {
  useCreateTransfer,
  useListTransferCandidates,
} from '../../api/endpoints/transfers/transfers';
import type { CreateTransferRequest, TransferCandidate } from '../../api/model';
import { describeError } from '../../app/errors';
import { ApiError } from '../../app/http';
import { useIdempotencyKeys } from '../../app/idempotency';
import { canManageBranch } from '../../app/permissions';
import { useSession } from '../../app/session';
import { formatDate } from '../availability/availabilityFormat';
import { BranchTimeInput } from '../availability/BranchTimeInput';
import { useBranchList } from '../availability/useBranchList';
import { ProductPicker } from '../catalogue/ProductPicker';
import { AssetStatusTag } from '../assets/AssetStatusTag';
import { formatClock } from '../orders/orderFormat';
import { refreshTransfer } from './transferCache';
import { describeBlocker, maxTransferNoteLength, maxTransferUnits } from './transferFormat';

/** A unit chosen to go, with its tag for the list. */
interface ChosenUnit {
  assetId: number;
  assetTag: string;
}

const fieldLabels: Record<string, string> = {
  fromBranchId: 'From',
  toBranchId: 'To',
  dispatchAt: 'Dispatch',
  arriveAt: 'Arrival',
  assetIds: 'Units',
  note: 'Note',
};

/**
 * Plans a transfer: the two branches, the dispatch on the source's clock and the arrival on the
 * destination's, each with the branch's hours that day, then the units, product by product, from
 * those that could go at the dispatch. For region managers within their region, and admins.
 */
export function NewTransferPage() {
  const me = useSession();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const branches = useBranchList();
  const [fromBranchId, setFromBranchId] = useState<number>();
  const [toBranchId, setToBranchId] = useState<number>();
  const [dispatchAt, setDispatchAt] = useState<string>();
  const [arriveAt, setArriveAt] = useState<string>();
  const [productId, setProductId] = useState<number>();
  const [chosen, setChosen] = useState<ChosenUnit[]>([]);
  const [note, setNote] = useState('');
  const [problem, setProblem] = useState<unknown>(null);
  const keys = useIdempotencyKeys();
  const create = useCreateTransfer({ mutation: { meta: { handlesErrors: true } } });

  const managed = branches.items.filter((b) => b.isActive && canManageBranch(me, b));
  const from = branches.find(fromBranchId);
  const to = branches.find(toBranchId);
  const options = (list: typeof managed) =>
    list.map((b) => ({ value: b.id, label: `${b.code} ${b.name}` }));
  const arrivesTooSoon =
    dispatchAt !== undefined &&
    arriveAt !== undefined &&
    from?.timeZoneId === to?.timeZoneId &&
    arriveAt <= dispatchAt;

  const missing =
    fromBranchId === undefined
      ? 'Choose the branch the units leave.'
      : toBranchId === undefined
        ? 'Choose the branch they go to.'
        : dispatchAt === undefined || arriveAt === undefined
          ? 'Choose the dispatch and the arrival.'
          : chosen.length === 0
            ? 'Choose at least one unit.'
            : null;

  const submit = async () => {
    if (fromBranchId === undefined || toBranchId === undefined || !dispatchAt || !arriveAt) {
      return;
    }

    setProblem(null);
    const data: CreateTransferRequest = {
      fromBranchId,
      toBranchId,
      dispatchAt,
      arriveAt,
      assetIds: chosen.map((unit) => unit.assetId),
      note: note.trim() === '' ? null : note.trim(),
    };
    try {
      const saved = await create.mutateAsync({
        data,
        headers: { 'Idempotency-Key': keys.keyFor(data) },
      });
      keys.settle();
      void refreshTransfer(queryClient, saved);
      notification.success({ title: `Transfer ${saved.number} requested.` });
      void navigate(`/transfers/${saved.id}`);
    } catch (error) {
      keys.settle(error);
      setProblem(error);
    }
  };

  if (branches.items.length > 0 && managed.length === 0) {
    return (
      <Card>
        <Link to="/transfers">All transfers</Link>
        <Typography.Title level={3}>New transfer</Typography.Title>
        <Alert
          type="info"
          showIcon
          title="Region managers and admins plan transfers. Staff dispatch and receive them."
        />
      </Card>
    );
  }

  return (
    <Card>
      <Link to="/transfers">All transfers</Link>
      <Typography.Title level={3}>New transfer</Typography.Title>
      <Flex vertical gap="middle" style={{ maxWidth: 900 }}>
        <Form layout="vertical" component="div">
          <Flex gap="large" wrap>
            <Form.Item label="From">
              <Select
                aria-label="From"
                placeholder="The branch the units leave"
                value={fromBranchId}
                options={options(managed)}
                onChange={(id: number) => {
                  setFromBranchId(id);
                  setChosen([]);
                  if (id === toBranchId) {
                    setToBranchId(undefined);
                  }
                }}
                style={{ width: 260 }}
              />
            </Form.Item>
            <Form.Item label="To">
              <Select
                aria-label="To"
                placeholder="The branch they go to"
                value={toBranchId}
                options={options(managed.filter((b) => b.id !== fromBranchId))}
                onChange={(id: number) => setToBranchId(id)}
                style={{ width: 260 }}
              />
            </Form.Item>
          </Flex>
          <Flex gap="large" wrap>
            <Form.Item
              label={`Dispatch${from ? ` (${from.code}'s clock, ${from.timeZoneId})` : ''}`}
            >
              <BranchTimeInput
                type="datetime-local"
                label="Dispatch"
                value={dispatchAt}
                onChange={setDispatchAt}
              />
              {from && dispatchAt && (
                <BranchDayHours branchId={from.id} date={dispatchAt.slice(0, 10)} />
              )}
            </Form.Item>
            <Form.Item label={`Arrival${to ? ` (${to.code}'s clock, ${to.timeZoneId})` : ''}`}>
              <BranchTimeInput
                type="datetime-local"
                label="Arrival"
                value={arriveAt}
                invalid={arrivesTooSoon}
                onChange={setArriveAt}
              />
              {to && arriveAt && <BranchDayHours branchId={to.id} date={arriveAt.slice(0, 10)} />}
            </Form.Item>
          </Flex>
        </Form>
        <section aria-label="Units">
          <Typography.Title level={4}>
            Units ({chosen.length} of up to {maxTransferUnits})
          </Typography.Title>
          {chosen.length > 0 && (
            <Space wrap style={{ marginBottom: 12 }}>
              {chosen.map((unit) => (
                <Tag
                  key={unit.assetId}
                  closable
                  closeIcon={<CloseOutlined aria-label={`Remove ${unit.assetTag}`} />}
                  onClose={() => setChosen(chosen.filter((c) => c.assetId !== unit.assetId))}
                >
                  {unit.assetTag}
                </Tag>
              ))}
            </Space>
          )}
          {from === undefined || dispatchAt === undefined ? (
            <Typography.Paragraph type="secondary">
              Choose the source and the dispatch to see which units can go.
            </Typography.Paragraph>
          ) : (
            <Flex vertical gap="small">
              <ProductPicker
                label="Product"
                value={productId}
                onChange={setProductId}
                width={360}
              />
              {productId !== undefined && (
                <Candidates
                  branchId={from.id}
                  productId={productId}
                  dispatchAt={dispatchAt}
                  chosen={chosen}
                  onChange={setChosen}
                />
              )}
            </Flex>
          )}
        </section>
        <Form layout="vertical" component="div">
          <Form.Item label="Note (optional)" htmlFor="transfer-note">
            <Input.TextArea
              id="transfer-note"
              rows={2}
              maxLength={maxTransferNoteLength}
              showCount
              value={note}
              onChange={(event) => setNote(event.target.value)}
            />
          </Form.Item>
        </Form>
        {problem !== null && <SaveProblem error={problem} chosen={chosen} />}
        <Flex justify="flex-end" align="center" gap="middle">
          {missing && <Typography.Text type="secondary">{missing}</Typography.Text>}
          <Button
            type="primary"
            disabled={missing !== null}
            loading={create.isPending}
            onClick={() => void submit()}
          >
            Request transfer
          </Button>
        </Flex>
      </Flex>
    </Card>
  );
}

/** The product's units at the source, ticked to go; those that cannot go say why. */
function Candidates({
  branchId,
  productId,
  dispatchAt,
  chosen,
  onChange,
}: {
  branchId: number;
  productId: number;
  dispatchAt: string;
  chosen: ChosenUnit[];
  onChange: (chosen: ChosenUnit[]) => void;
}) {
  const candidates = useListTransferCandidates({ branchId, productId, dispatchAt });
  const isChosen = (unit: TransferCandidate) => chosen.some((c) => c.assetId === unit.assetId);
  const full = chosen.length >= maxTransferUnits;
  return (
    <Table<TransferCandidate>
      rowKey="assetId"
      size="small"
      pagination={false}
      loading={candidates.isFetching}
      dataSource={candidates.data}
      locale={{ emptyText: 'This branch has no units of the product.' }}
      scroll={{ x: 'max-content' }}
      columns={[
        {
          key: 'send',
          title: 'Send',
          render: (_, unit) => (
            <Checkbox
              aria-label={`Send ${unit.assetTag}`}
              checked={isChosen(unit)}
              disabled={!unit.canGo || (full && !isChosen(unit))}
              onChange={(event) =>
                onChange(
                  event.target.checked
                    ? [...chosen, { assetId: unit.assetId, assetTag: unit.assetTag }]
                    : chosen.filter((c) => c.assetId !== unit.assetId),
                )
              }
            />
          ),
        },
        { key: 'tag', title: 'Unit', dataIndex: 'assetTag' },
        {
          key: 'status',
          title: 'Status',
          render: (_, unit) => <AssetStatusTag status={unit.status} />,
        },
        {
          key: 'free',
          title: 'At the dispatch',
          render: (_, unit) =>
            unit.blockedBy === null ? (
              'Free'
            ) : (
              <Typography.Text type="secondary">{describeBlocker(unit.blockedBy)}</Typography.Text>
            ),
        },
      ]}
    />
  );
}

/** The branch's hours on one day, from its calendar. */
function BranchDayHours({ branchId, date }: { branchId: number; date: string }) {
  const calendar = useGetBranchCalendar(branchId, { from: date, to: date });
  const day = calendar.data?.[0];
  if (!day) {
    return calendar.isPending ? <Spin size="small" /> : null;
  }

  return (
    <Typography.Paragraph type="secondary" style={{ margin: '4px 0 0' }}>
      {day.isOpen && day.opensAt && day.closesAt
        ? `${formatDate(day.date)}: open ${formatClock(day.opensAt)} to ${formatClock(day.closesAt)}`
        : `${formatDate(day.date)}: closed${day.closureReason ? ` (${day.closureReason})` : ''}`}
    </Typography.Paragraph>
  );
}

/** Why the API did not take the transfer: each field it named, or its reason. */
function SaveProblem({ error, chosen }: { error: unknown; chosen: ChosenUnit[] }) {
  if (error instanceof ApiError && error.code === 'VALIDATION_FAILED') {
    const label = (key: string) => {
      const unit = /^assetIds\[(\d+)\]$/.exec(key);
      const tag = unit && chosen[Number(unit[1])]?.assetTag;
      return tag ? `Unit ${tag}` : (fieldLabels[key] ?? key);
    };
    return (
      <Alert
        type="error"
        showIcon
        title="The transfer was not requested."
        description={
          <ul style={{ margin: 0, paddingLeft: 20 }}>
            {Object.entries(error.fieldErrors).flatMap(([key, messages]) =>
              messages.map((message) => (
                <li key={`${key}:${message}`}>
                  {label(key)}: {message}
                </li>
              )),
            )}
          </ul>
        }
      />
    );
  }

  const { title, detail } = describeError(error);
  return <Alert type="error" showIcon title={title} description={detail} />;
}

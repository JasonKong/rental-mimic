import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Alert,
  App,
  Button,
  Descriptions,
  Flex,
  Form,
  Input,
  Select,
  Space,
  Spin,
  Steps,
  Typography,
} from 'antd';
import { useState } from 'react';
import { useNavigate } from 'react-router';
import { useGetBranchCalendar } from '../../api/endpoints/branches/branches';
import {
  getGetOrderQueryKey,
  useConfirmOrder,
  useCreateOrder,
  useUpdateOrder,
} from '../../api/endpoints/orders/orders';
import { getQuote } from '../../api/endpoints/pricing/pricing';
import type { OrderResponse, QuoteRequest, QuoteResponse } from '../../api/model';
import { describeError } from '../../app/errors';
import { ApiError } from '../../app/http';
import { useIdempotencyKeys } from '../../app/idempotency';
import { canWorkAt } from '../../app/permissions';
import { useSession } from '../../app/session';
import { formatDate } from '../availability/availabilityFormat';
import { addDays, todayAt } from '../availability/availabilityParams';
import { BranchTimeInput } from '../availability/BranchTimeInput';
import { useBranchList } from '../availability/useBranchList';
import { CustomerPicker } from '../customers/CustomerPicker';
import { describeField } from '../quotes/quoteFormat';
import { QuoteResult } from '../quotes/QuoteResult';
import { refreshOrder } from './orderCache';
import {
  maxNotesLength,
  orderSteps,
  stepProblem,
  toCreateRequest,
  toQuoteRequest,
  toUpdateRequest,
  draftOf,
  type OrderDraft,
} from './orderDraft';
import { formatClock, formatOrderTime } from './orderFormat';
import { OrderLinesEditor } from './OrderLinesEditor';
import { useFormHolds, type FormHolds } from './useFormHolds';

const reviewStep = orderSteps.length - 1;

/**
 * Writes a new order, or edits a quote or a reserved order, in steps: the customer, the dates,
 * the products with what is free and the live price, then a review. A new order is saved as a
 * quote or confirmed; while staff review it the form holds its units, and confirming converts
 * those holds. An edit saves the changes, which the API prices again and, for a reserved order,
 * allocates again.
 */
export function OrderForm({ order }: { order?: OrderResponse }) {
  const me = useSession();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const branches = useBranchList();
  const holds = useFormHolds();
  const [step, setStep] = useState(0);
  const [draft, setDraft] = useState<OrderDraft>(() =>
    order ? draftOf(order) : { branchId: me.homeBranchId ?? undefined, lines: [], notes: '' },
  );
  const [problem, setProblem] = useState<unknown>(null);
  const [saving, setSaving] = useState(false);
  const [created, setCreated] = useState<OrderResponse | null>(null);
  const createKeys = useIdempotencyKeys();
  const confirmKeys = useIdempotencyKeys();
  const updateKeys = useIdempotencyKeys();
  const create = useCreateOrder({ mutation: { meta: { handlesErrors: true } } });
  const confirm = useConfirmOrder({ mutation: { meta: { handlesErrors: true } } });
  const update = useUpdateOrder({ mutation: { meta: { handlesErrors: true } } });

  const branch = branches.find(draft.branchId);
  const timeZone = order?.branch.timeZoneId ?? branch?.timeZoneId;
  const tomorrow = timeZone && addDays(todayAt(timeZone), 1);
  const current: OrderDraft = {
    ...draft,
    pickupAt: draft.pickupAt ?? (tomorrow && `${tomorrow}T08:00`),
    returnAt: draft.returnAt ?? (tomorrow && `${tomorrow}T17:00`),
  };
  const request = toQuoteRequest(current);
  const quote = useQuery({
    queryKey: ['quote', request],
    queryFn: ({ signal }) => getQuote(request as QuoteRequest, { signal }),
    enabled: request !== undefined,
    placeholderData: keepPreviousData,
    meta: { handlesErrors: true },
  });

  const change = (next: Partial<OrderDraft>) => setDraft({ ...current, ...next });
  const blocked = stepProblem(current, step);

  const goTo = (next: number) => {
    setProblem(null);
    if (step === reviewStep && next < reviewStep) {
      void holds.release();
    }

    if (next === reviewStep && !order && current.branchId !== undefined) {
      void holds.place(
        current.branchId,
        current.pickupAt ?? '',
        current.returnAt ?? '',
        current.lines,
      );
    }

    setStep(next);
  };

  const leave = (saved: OrderResponse, title: string) => {
    void refreshOrder(queryClient, saved);
    notification.success({ title });
    void navigate(`/orders/${saved.id}`);
  };

  /** The order as a quote: the one created already if confirming it failed on the way. */
  const createOnce = async (): Promise<OrderResponse | null> => {
    if (created) {
      return created;
    }

    const data = toCreateRequest(current);
    try {
      const saved = await create.mutateAsync({
        data,
        headers: { 'Idempotency-Key': createKeys.keyFor(data) },
      });
      createKeys.settle();
      setCreated(saved);
      return saved;
    } catch (error) {
      createKeys.settle(error);
      setProblem(error);
      return null;
    }
  };

  const saveQuote = async () => {
    setProblem(null);
    setSaving(true);
    const saved = await createOnce();
    setSaving(false);
    if (saved) {
      await holds.release();
      leave(saved, `Quote ${saved.number} saved.`);
    }
  };

  const confirmOrder = async () => {
    setProblem(null);
    setSaving(true);
    const saved = await createOnce();
    if (!saved) {
      setSaving(false);
      return;
    }

    const data = { holdGroupIds: holds.held.map((line) => line.hold.groupId) };
    try {
      const confirmed = await confirm.mutateAsync({
        id: saved.id,
        data,
        headers: {
          'If-Match': `"${saved.version}"`,
          'Idempotency-Key': confirmKeys.keyFor({ id: saved.id, version: saved.version, data }),
        },
      });
      confirmKeys.settle();
      holds.forget();
      leave(confirmed, `Order ${confirmed.number} confirmed.`);
    } catch (error) {
      confirmKeys.settle(error);
      setSaving(false);
      if (!(error instanceof ApiError)) {
        setProblem(error);
        return;
      }

      // The API refused: the order stays a quote, which its page now shows.
      void refreshOrder(queryClient, saved);
      notification.error({
        title: `Quote ${saved.number} was saved but not confirmed.`,
        description: describeError(error).title,
      });
      void navigate(`/orders/${saved.id}`);
    }
  };

  const saveChanges = async (editing: OrderResponse) => {
    setProblem(null);
    setSaving(true);
    const data = toUpdateRequest(current);
    try {
      const saved = await update.mutateAsync({
        id: editing.id,
        data,
        headers: {
          'If-Match': `"${editing.version}"`,
          'Idempotency-Key': updateKeys.keyFor({ version: editing.version, data }),
        },
      });
      updateKeys.settle();
      leave(saved, `Order ${saved.number} saved.`);
    } catch (error) {
      updateKeys.settle(error);
      setSaving(false);
      if (error instanceof ApiError && error.code === 'STALE_VERSION') {
        notification.warning({
          title: 'Someone else changed this order.',
          description: 'The page now shows their version. Edit it again to make your change.',
        });
        void queryClient.invalidateQueries({ queryKey: getGetOrderQueryKey(editing.id) });
        void navigate(`/orders/${editing.id}`);
        return;
      }

      setProblem(error);
    }
  };

  const branchOptions = branches.items
    .filter((b) => b.isActive && canWorkAt(me, b))
    .map((b) => ({ value: b.id, label: `${b.code} ${b.name}` }));
  const period =
    current.branchId !== undefined && current.pickupAt && current.returnAt && step >= 1
      ? { branchId: current.branchId, from: current.pickupAt, to: current.returnAt }
      : undefined;

  return (
    <Flex vertical gap="middle">
      <Steps
        current={step}
        items={orderSteps.map((title) => ({ title }))}
        onChange={(next) => next < step && goTo(next)}
      />
      {step === 0 && (
        <Form layout="vertical" component="div" style={{ maxWidth: 480 }}>
          <Form.Item label="Branch">
            {order ? (
              <Typography.Text>
                {order.branch.code} {order.branch.name}
              </Typography.Text>
            ) : (
              <Select
                aria-label="Branch"
                placeholder="Choose a branch"
                value={current.branchId}
                options={branchOptions}
                onChange={(branchId: number) => change({ branchId })}
              />
            )}
          </Form.Item>
          <Form.Item label="Customer">
            <CustomerPicker
              label="Customer"
              placeholder="Search by code, name, email or phone"
              value={current.customerId}
              onChange={(customerId) => change({ customerId })}
            />
          </Form.Item>
        </Form>
      )}
      {step === 1 && (
        <DatesStep
          draft={current}
          timeZone={timeZone}
          onChange={(pickupAt, returnAt) => change({ pickupAt, returnAt })}
        />
      )}
      {step === 2 && (
        <>
          {order?.status === 'Reserved' && (
            <Alert
              type="info"
              showIcon
              title="The free counts include the units this order has. Saving gives them up and allocates again, preferring the same units."
            />
          )}
          <OrderLinesEditor
            lines={current.lines}
            onChange={(lines) => change({ lines })}
            period={period}
            orderId={order?.id}
          />
          <QuoteResult
            quote={quote}
            ready={request !== undefined}
            why="Add a product to see its price."
            timeZone={timeZone}
          />
        </>
      )}
      {step === reviewStep && (
        <>
          <QuoteResult quote={quote} ready={request !== undefined} why="" timeZone={timeZone} />
          <Form layout="vertical" component="div">
            <Form.Item label="Notes (optional)" htmlFor="order-notes">
              <Input.TextArea
                id="order-notes"
                rows={2}
                maxLength={maxNotesLength}
                showCount
                value={current.notes}
                onChange={(event) => change({ notes: event.target.value })}
              />
            </Form.Item>
          </Form>
          {!order && <HoldStatus holds={holds} quote={quote.data} />}
          {problem !== null && <SaveProblem error={problem} />}
        </>
      )}
      <Flex justify="space-between" align="center" gap="middle">
        {step > 0 ? (
          <Button onClick={() => goTo(step - 1)} disabled={saving}>
            Back
          </Button>
        ) : (
          <span />
        )}
        {step < reviewStep && (
          <Space>
            {blocked && <Typography.Text type="secondary">{blocked}</Typography.Text>}
            <Button type="primary" disabled={blocked !== null} onClick={() => goTo(step + 1)}>
              Next
            </Button>
          </Space>
        )}
        {step === reviewStep && !order && (
          <Space>
            <Button
              onClick={() => void saveQuote()}
              loading={saving && !confirm.isPending}
              disabled={saving || holds.holding}
            >
              Save as quote
            </Button>
            <Button
              type="primary"
              onClick={() => void confirmOrder()}
              loading={saving && confirm.isPending}
              disabled={saving || holds.holding}
            >
              Confirm order
            </Button>
          </Space>
        )}
        {step === reviewStep && order && (
          <Button type="primary" loading={saving} onClick={() => void saveChanges(order)}>
            Save changes
          </Button>
        )}
      </Flex>
    </Flex>
  );
}

/** The pickup and return on the branch's clock, and the branch's hours on those days. */
function DatesStep({
  draft,
  timeZone,
  onChange,
}: {
  draft: OrderDraft;
  timeZone: string | undefined;
  onChange: (pickupAt: string | undefined, returnAt: string | undefined) => void;
}) {
  const endsTooSoon =
    draft.pickupAt !== undefined &&
    draft.returnAt !== undefined &&
    draft.returnAt <= draft.pickupAt;
  return (
    <Flex vertical gap="small">
      <Space wrap>
        <BranchTimeInput
          type="datetime-local"
          label="Pickup"
          value={draft.pickupAt}
          onChange={(pickupAt) => onChange(pickupAt, draft.returnAt)}
        />
        <Typography.Text>to</Typography.Text>
        <BranchTimeInput
          type="datetime-local"
          label="Return"
          value={draft.returnAt}
          invalid={endsTooSoon}
          onChange={(returnAt) => onChange(draft.pickupAt, returnAt)}
        />
      </Space>
      {timeZone && (
        <Typography.Text type="secondary">
          Times are on the branch&apos;s clock ({timeZone}).
        </Typography.Text>
      )}
      {draft.branchId !== undefined && draft.pickupAt && draft.returnAt && !endsTooSoon && (
        <OpeningHours
          branchId={draft.branchId}
          pickupDate={draft.pickupAt.slice(0, 10)}
          returnDate={draft.returnAt.slice(0, 10)}
        />
      )}
    </Flex>
  );
}

/** The branch's hours on the pickup day and the return day, from its calendar. */
function OpeningHours({
  branchId,
  pickupDate,
  returnDate,
}: {
  branchId: number;
  pickupDate: string;
  returnDate: string;
}) {
  const calendar = useGetBranchCalendar(branchId, { from: pickupDate, to: returnDate });
  const days = calendar.data;
  if (!days || days.length === 0) {
    return calendar.isPending ? <Spin size="small" /> : null;
  }

  const describe = (day: (typeof days)[number]) =>
    day.isOpen && day.opensAt && day.closesAt
      ? `${formatDate(day.date)}: open ${formatClock(day.opensAt)} to ${formatClock(day.closesAt)}`
      : `${formatDate(day.date)}: closed${day.closureReason ? ` (${day.closureReason})` : ''}`;
  const first = days[0];
  const last = days[days.length - 1];
  return (
    <Descriptions
      size="small"
      column={1}
      items={[
        ...(first ? [{ key: 'pickup', label: 'Pickup day', children: describe(first) }] : []),
        ...(last ? [{ key: 'return', label: 'Return day', children: describe(last) }] : []),
      ]}
    />
  );
}

/** What the form holds for the order while staff review it, and the lines it could not hold. */
function HoldStatus({ holds, quote }: { holds: FormHolds; quote: QuoteResponse | undefined }) {
  const productOf = (productId: number) => {
    const line = quote?.lines.find((l) => l.productId === productId);
    return line ? `${line.sku} ${line.productName}` : `Product ${productId}`;
  };

  if (holds.holding) {
    return (
      <Space>
        <Spin size="small" />
        <Typography.Text>Holding the units…</Typography.Text>
      </Space>
    );
  }

  const until = holds.held
    .map((line) => line.hold.expiresAt)
    .sort()
    .at(0);
  return (
    <>
      {holds.held.length > 0 && until && (
        <Alert
          type="info"
          showIcon
          title={`Units held for this order until ${formatOrderTime(until).split(', ')[1]}`}
          description={holds.held
            .map(
              (line) =>
                `${productOf(line.productId)}: ${line.hold.assets.map((a) => a.assetTag).join(', ')}`,
            )
            .join('; ')}
        />
      )}
      {holds.failed.length > 0 && (
        <Alert
          type="warning"
          showIcon
          title="Some units could not be held. Confirming needs them to be free; a quote does not."
          description={
            <ul style={{ margin: 0, paddingLeft: 20 }}>
              {holds.failed.map((line) => (
                <li key={line.productId}>
                  {productOf(line.productId)}: {describeError(line.error).title}
                </li>
              ))}
            </ul>
          }
        />
      )}
    </>
  );
}

/** Why the API did not save the order: each field it named, or its reason. */
function SaveProblem({ error }: { error: unknown }) {
  if (error instanceof ApiError && error.code === 'VALIDATION_FAILED') {
    return (
      <Alert
        type="error"
        showIcon
        title="The order was not saved."
        description={
          <ul style={{ margin: 0, paddingLeft: 20 }}>
            {Object.entries(error.fieldErrors).flatMap(([key, messages]) =>
              messages.map((message) => (
                <li key={`${key}:${message}`}>
                  {describeField(key)}: {message}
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

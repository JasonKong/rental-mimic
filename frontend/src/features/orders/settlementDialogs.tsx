import { useQueryClient } from '@tanstack/react-query';
import { Alert, App, Form, Input, InputNumber, Modal, Select } from 'antd';
import {
  useAddOrderCharge,
  useAddOrderPayment,
  useGetOrderSettlement,
  useReturnDepositToCard,
} from '../../api/endpoints/orders/orders';
import type {
  ChargeType,
  OrderResponse,
  PaymentKind,
  PaymentMethod,
  SettlementResponse,
} from '../../api/model';
import { ChargeType as ChargeTypes, PaymentMethod as PaymentMethods } from '../../api/model';
import { describeError } from '../../app/errors';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { useIdempotencyKeys } from '../../app/idempotency';
import { formatMoney } from '../quotes/quoteFormat';
import { refreshSettlement } from './orderCache';
import {
  balanceSide,
  chargeTypeLabels,
  maxChargeAmount,
  maxChargeDescriptionLength,
  maxReferenceLength,
  maxWriteOffReasonLength,
  paymentMethodLabels,
  unsignedAmount,
} from './settlementFormat';

interface ChargeValues {
  type: ChargeType;
  assetId?: number;
  description: string;
  amount: number;
}

/** What a settlement change does when it works: the order and everything on it is read again. */
function useSettled(order: OrderResponse, done: string, onClose: () => void) {
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  return (settlement: SettlementResponse) => {
    void refreshSettlement(queryClient, order.id, settlement);
    notification.success({ title: done });
    onClose();
  };
}

/**
 * Adds a charge to a returned order: damage (naming a unit that came back damaged), cleaning or
 * something else. The amount is before tax; the API adds the order's tax rate.
 */
export function ChargeDialog({
  order,
  settlement,
  onClose,
}: {
  order: OrderResponse;
  settlement: SettlementResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<ChargeValues>();
  const type = Form.useWatch('type', form);
  const keys = useIdempotencyKeys();
  const handleError = useFormErrorHandler(form);
  const settled = useSettled(order, `Charge added to order ${order.number}.`, onClose);
  const add = useAddOrderCharge({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        keys.settle();
        settled(saved);
      },
      onError: (error) => {
        keys.settle(error);
        handleError(error);
      },
    },
  });
  const damaged = order.lines.flatMap((line) =>
    line.assets.filter((unit) => unit.returnCondition === 'Damaged'),
  );

  return (
    <Modal
      open
      title={`Add a charge to order ${order.number}`}
      okText="Add charge"
      cancelText="Cancel"
      confirmLoading={add.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Form
        form={form}
        layout="vertical"
        initialValues={{ type: damaged.length > 0 ? ChargeTypes.Damage : ChargeTypes.Cleaning }}
        onFinish={(values) => {
          const data = {
            type: values.type,
            description: values.description.trim(),
            amount: values.amount,
            assetId: values.type === 'Damage' ? (values.assetId ?? null) : null,
          };
          add.mutate({
            id: order.id,
            data,
            headers: {
              'If-Match': `"${settlement.version}"`,
              'Idempotency-Key': keys.keyFor({ version: settlement.version, data }),
            },
          });
        }}
      >
        <Form.Item label="Type" name="type">
          <Select
            options={Object.values(ChargeTypes).map((value) => ({
              value,
              label: chargeTypeLabels[value],
            }))}
          />
        </Form.Item>
        {type === 'Damage' && damaged.length > 0 && (
          <Form.Item label="Damaged unit (optional)" name="assetId">
            <Select
              allowClear
              placeholder="Which unit"
              options={damaged.map((unit) => ({ value: unit.assetId, label: unit.assetTag }))}
            />
          </Form.Item>
        )}
        <Form.Item
          label="What it is for"
          name="description"
          rules={[
            { required: true, whitespace: true, message: 'Say what the charge is for.' },
            {
              max: maxChargeDescriptionLength,
              message: `Use up to ${maxChargeDescriptionLength} characters.`,
            },
          ]}
        >
          <Input maxLength={maxChargeDescriptionLength} />
        </Form.Item>
        <Form.Item
          label={`Amount before tax (${order.currency})`}
          name="amount"
          rules={[{ required: true, message: 'Enter the amount.' }]}
        >
          <InputNumber min={0.01} max={maxChargeAmount} precision={2} style={{ width: '100%' }} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

interface PaymentValues {
  method: PaymentMethod;
  amount: number;
  reference?: string;
}

/**
 * Gives money the branch owes back to the card the online deposit was paid with (M22). The API
 * asks the payment provider and refuses more than the branch owes or the deposit has left.
 */
export function CardReturnDialog({
  order,
  settlement,
  onClose,
}: {
  order: OrderResponse;
  settlement: SettlementResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<{ amount: number }>();
  const keys = useIdempotencyKeys();
  const handleError = useFormErrorHandler(form);
  const settled = useSettled(
    order,
    `Money returned to the card for order ${order.number}.`,
    onClose,
  );
  const give = useReturnDepositToCard({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        keys.settle();
        settled(saved);
      },
      onError: (error) => {
        keys.settle(error);
        handleError(error);
      },
    },
  });
  const returnable = settlement.deposit?.returnable;

  return (
    <Modal
      open
      title={`Return money to the card for order ${order.number}`}
      okText="Return to card"
      cancelText="Cancel"
      confirmLoading={give.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <p>
        Up to {returnable && formatMoney(returnable)} can go back to the card the deposit was paid
        with. The payment provider moves the money; this cannot be undone here.
      </p>
      <Form
        form={form}
        layout="vertical"
        initialValues={{ amount: Number(returnable?.amount ?? 0) }}
        onFinish={({ amount }) => {
          const data = { amount };
          give.mutate({
            id: order.id,
            data,
            headers: {
              'If-Match': `"${settlement.version}"`,
              'Idempotency-Key': keys.keyFor({ version: settlement.version, data }),
            },
          });
        }}
      >
        <Form.Item
          label={`Amount (${order.currency})`}
          name="amount"
          rules={[{ required: true, message: 'Enter the amount.' }]}
        >
          <InputNumber min={0.01} precision={2} style={{ width: '100%' }} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/**
 * Takes a payment at the branch, or gives a refund. It records what happened: no money moves in
 * this app. The API refuses more than the balance, and says how much.
 */
export function PaymentDialog({
  order,
  settlement,
  kind,
  onClose,
}: {
  order: OrderResponse;
  settlement: SettlementResponse;
  kind: PaymentKind;
  onClose: () => void;
}) {
  const [form] = Form.useForm<PaymentValues>();
  const keys = useIdempotencyKeys();
  const handleError = useFormErrorHandler(form);
  const refund = kind === 'Refund';
  const settled = useSettled(
    order,
    refund
      ? `Refund recorded on order ${order.number}.`
      : `Payment recorded on order ${order.number}.`,
    onClose,
  );
  const add = useAddOrderPayment({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        keys.settle();
        settled(saved);
      },
      onError: (error) => {
        keys.settle(error);
        handleError(error);
      },
    },
  });

  return (
    <Modal
      open
      title={
        refund
          ? `Give a refund on order ${order.number}`
          : `Take a payment on order ${order.number}`
      }
      okText={refund ? 'Record refund' : 'Record payment'}
      cancelText="Cancel"
      confirmLoading={add.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <p>
        {refund ? 'The branch owes the customer ' : 'The customer owes '}
        {formatMoney({
          amount: unsignedAmount(settlement.balance.amount),
          currency: settlement.balance.currency,
        })}
        . This records the {refund ? 'refund' : 'payment'}; no money moves here.
      </p>
      <Form
        form={form}
        layout="vertical"
        initialValues={{
          method: PaymentMethods.Card,
          amount: Number(unsignedAmount(settlement.balance.amount)),
        }}
        onFinish={(values) => {
          const data = {
            kind,
            method: values.method,
            amount: values.amount,
            reference: values.reference?.trim() ? values.reference.trim() : null,
          };
          add.mutate({
            id: order.id,
            data,
            headers: {
              'If-Match': `"${settlement.version}"`,
              'Idempotency-Key': keys.keyFor({ version: settlement.version, data }),
            },
          });
        }}
      >
        <Form.Item label="How" name="method">
          <Select
            options={Object.values(PaymentMethods)
              // Money goes back to the card from the deposit, with its own button.
              .filter((value) => value !== PaymentMethods.Online)
              .map((value) => ({ value, label: paymentMethodLabels[value] }))}
          />
        </Form.Item>
        <Form.Item
          label={`Amount (${order.currency})`}
          name="amount"
          rules={[{ required: true, message: 'Enter the amount.' }]}
        >
          <InputNumber min={0.01} precision={2} style={{ width: '100%' }} />
        </Form.Item>
        <Form.Item
          label="Receipt or reference (optional)"
          name="reference"
          rules={[
            { max: maxReferenceLength, message: `Use up to ${maxReferenceLength} characters.` },
          ]}
        >
          <Input maxLength={maxReferenceLength} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/**
 * Closes the order and invoices it. It shows the balance first: settled closes; money still owed
 * needs a payment, or, for a region manager or an admin, a write-off with a reason; money the
 * branch owes needs a refund first. The API decides; this only reads what it says.
 */
export function CloseDialog({
  order,
  busy,
  onClose,
  onConfirm,
}: {
  order: OrderResponse;
  busy: boolean;
  onClose: () => void;
  onConfirm: (writeOffReason: string | null) => void;
}) {
  const settlement = useGetOrderSettlement(order.id, { query: { meta: { handlesErrors: true } } });
  const [form] = Form.useForm<{ reason: string }>();
  const data = settlement.data;
  const side = data === undefined ? null : balanceSide(data);
  const owed = data === undefined ? '' : formatMoney(data.balance);
  const mayClose = side === 'settled' || (side === 'owed' && data?.canWriteOff === true);

  return (
    <Modal
      open
      title={`Close order ${order.number}?`}
      okText={side === 'owed' ? 'Write off and close' : 'Close and invoice'}
      okButtonProps={{ disabled: !mayClose }}
      cancelText="Not now"
      confirmLoading={busy || settlement.isPending}
      onOk={() => (side === 'owed' ? form.submit() : onConfirm(null))}
      onCancel={onClose}
      destroyOnHidden
    >
      {settlement.isError && (
        <Alert type="error" showIcon title={describeError(settlement.error).title} />
      )}
      {side === 'settled' && (
        <p>Nothing is owed. Closing makes the totals final and issues the invoice.</p>
      )}
      {side === 'refundable' && data !== undefined && (
        <Alert
          type="warning"
          showIcon
          title={`The branch owes the customer ${formatMoney({ amount: unsignedAmount(data.balance.amount), currency: data.balance.currency })}`}
          description="Give the refund first, then close."
        />
      )}
      {side === 'owed' && (
        <>
          <Alert
            type="warning"
            showIcon
            title={`The customer still owes ${owed}`}
            description={
              data?.canWriteOff === true
                ? 'Take the payment first, or write it off with a reason. A write-off is recorded on the order and its invoice.'
                : 'Take the payment first. Only a region manager or an admin can write it off.'
            }
          />
          {data?.canWriteOff === true && (
            <Form
              form={form}
              layout="vertical"
              style={{ marginTop: 16 }}
              onFinish={({ reason }) => onConfirm(reason.trim())}
            >
              <Form.Item
                label="Reason for the write-off"
                name="reason"
                rules={[
                  { required: true, whitespace: true, message: 'Say why it is written off.' },
                  {
                    max: maxWriteOffReasonLength,
                    message: `Use up to ${maxWriteOffReasonLength} characters.`,
                  },
                ]}
              >
                <Input.TextArea rows={2} maxLength={maxWriteOffReasonLength} showCount />
              </Form.Item>
            </Form>
          )}
        </>
      )}
    </Modal>
  );
}

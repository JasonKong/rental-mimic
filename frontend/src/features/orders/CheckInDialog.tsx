import { useQueryClient } from '@tanstack/react-query';
import { Alert, App, Checkbox, Form, Input, Modal, Radio, Typography } from 'antd';
import { useRef } from 'react';
import { useCheckInOrder } from '../../api/endpoints/orders/orders';
import type { OrderResponse } from '../../api/model';
import type { FieldNamePath } from '../../app/errors';
import { useIdempotencyKeys } from '../../app/idempotency';
import { maxNoteLength, unitsOf, useHandoverErrors } from './handover';
import { refreshOrder } from './orderCache';
import { returnConditionLabels } from './orderStatus';

type Condition = 'Good' | 'Damaged';

interface CheckInValues {
  units: { back: boolean; condition: Condition; note?: string }[];
}

const conditionOptions = (['Good', 'Damaged'] as const).map((condition) => ({
  value: condition,
  label: returnConditionLabels[condition],
}));

/**
 * Checks units of an order on rent back in. It lists the units still out, each ticked as back
 * until staff untick it, with its condition, good unless staff say otherwise, and a note that a
 * damaged unit needs. Only the ticked units are sent. The order stays on rent until its last
 * unit is back; the API prices each unit for the time it was out and sends damaged units for
 * repair.
 */
export function CheckInDialog({ order, onClose }: { order: OrderResponse; onClose: () => void }) {
  const units = unitsOf(order).filter(({ unit }) => unit.returnedAt === null);
  const [form] = Form.useForm<CheckInValues>();
  const chosen = Form.useWatch('units', form);
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const keys = useIdempotencyKeys();
  // The form's index of each unit sent, so the API's `units[i]` errors land on the right unit.
  const sentIndexes = useRef<number[]>([]);
  const errors = useHandoverErrors(form, order, onClose, {
    mapField: (path: FieldNamePath) =>
      path[0] === 'units' && typeof path[1] === 'number'
        ? ['units', sentIndexes.current[path[1]] ?? path[1], ...path.slice(2)]
        : path,
  });
  const checkIn = useCheckInOrder({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        keys.settle();
        void refreshOrder(queryClient, saved);
        const out = unitsOf(saved).filter(({ unit }) => unit.returnedAt === null).length;
        notification.success(
          saved.status === 'OnRent'
            ? {
                title: `Units of order ${saved.number} checked in.`,
                description: `${out} ${out === 1 ? 'unit is' : 'units are'} still out. The total so far is ${saved.total.currency} ${saved.total.amount}.`,
              }
            : {
                title: `Order ${saved.number} checked in.`,
                description: `The total for the time it was out is ${saved.total.currency} ${saved.total.amount}.`,
              },
        );
        onClose();
      },
      onError: (error) => {
        keys.settle(error);
        errors.handle(error);
      },
    },
  });

  const send = ({ units: values }: CheckInValues) => {
    errors.clearProblem();
    const indexes = units.map((_, index) => index).filter((index) => values[index]?.back ?? true);
    sentIndexes.current = indexes;
    const data = {
      units: indexes.map((index) => {
        const note = values[index]?.note?.trim();
        return {
          assetId: units[index]!.unit.assetId,
          condition: values[index]?.condition ?? 'Good',
          note: note ? note : null,
        };
      }),
    };
    checkIn.mutate({
      id: order.id,
      data,
      headers: {
        'If-Match': `"${order.version}"`,
        'Idempotency-Key': keys.keyFor({ version: order.version, data }),
      },
    });
  };

  const isBack = (index: number) => chosen?.[index]?.back ?? true;
  const backCount = units.filter((_, index) => isBack(index)).length;
  const anyDamaged = units.some(
    (_, index) => isBack(index) && chosen?.[index]?.condition === 'Damaged',
  );

  return (
    <Modal
      open
      title={`Check in order ${order.number}`}
      okText="Check in"
      okButtonProps={{ disabled: backCount === 0 }}
      confirmLoading={checkIn.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
      width={640}
    >
      <Typography.Paragraph type="secondary">
        Untick a unit that is not back yet: the order stays on rent until every unit is back. Each
        unit is priced for the time it was actually out.
      </Typography.Paragraph>
      {backCount === 0 && (
        <Alert
          type="info"
          showIcon
          title="Tick at least one unit that came back."
          style={{ marginBottom: 16 }}
        />
      )}
      {anyDamaged && (
        <Alert
          type="warning"
          showIcon
          title="Damaged units are sent for repair and cannot go out until they are back in service."
          style={{ marginBottom: 16 }}
        />
      )}
      {errors.problem && (
        <Alert
          type="error"
          showIcon
          title={errors.problem.title}
          description={errors.problem.detail}
          style={{ marginBottom: 16 }}
        />
      )}
      <Form<CheckInValues>
        form={form}
        name="checkIn"
        layout="vertical"
        initialValues={{ units: units.map(() => ({ back: true, condition: 'Good' })) }}
        onFinish={send}
      >
        {units.map(({ line, unit }, index) => {
          const label = `${unit.assetTag} ${line.sku} ${line.productName}`;
          const back = isBack(index);
          const damaged = back && chosen?.[index]?.condition === 'Damaged';
          return (
            <div key={unit.assetId} role="group" aria-label={label}>
              <Typography.Text strong>{label}</Typography.Text>
              <Form.Item
                name={['units', index, 'back']}
                valuePropName="checked"
                style={{ marginBottom: 8 }}
              >
                <Checkbox>Came back</Checkbox>
              </Form.Item>
              <Form.Item label="Condition" name={['units', index, 'condition']} hidden={!back}>
                <Radio.Group options={conditionOptions} />
              </Form.Item>
              <Form.Item
                label={damaged ? 'What is damaged' : 'Note (optional)'}
                name={['units', index, 'note']}
                hidden={!back}
                dependencies={[
                  ['units', index, 'condition'],
                  ['units', index, 'back'],
                ]}
                rules={[
                  {
                    required: damaged,
                    whitespace: true,
                    message: 'Describe the damage.',
                  },
                  { max: maxNoteLength, message: `Use up to ${maxNoteLength} characters.` },
                ]}
              >
                <Input maxLength={maxNoteLength} autoComplete="off" />
              </Form.Item>
            </div>
          );
        })}
      </Form>
    </Modal>
  );
}

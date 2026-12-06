import { useQueryClient } from '@tanstack/react-query';
import { Alert, App, Form, Input, Modal, Radio, Typography } from 'antd';
import { useCheckInOrder } from '../../api/endpoints/orders/orders';
import type { OrderResponse } from '../../api/model';
import { useIdempotencyKeys } from '../../app/idempotency';
import { maxNoteLength, unitsOf, useHandoverErrors } from './handover';
import { refreshOrder } from './orderCache';
import { returnConditionLabels } from './orderStatus';

type Condition = 'Good' | 'Damaged';

interface CheckInValues {
  units: { condition: Condition; note?: string }[];
}

const conditionOptions = (['Good', 'Damaged'] as const).map((condition) => ({
  value: condition,
  label: returnConditionLabels[condition],
}));

/**
 * Checks an order on rent back in: the condition of each unit, good unless staff say otherwise,
 * and a note that a damaged unit needs. The API prices the order again for the time it was out
 * and sends damaged units for repair.
 */
export function CheckInDialog({ order, onClose }: { order: OrderResponse; onClose: () => void }) {
  const units = unitsOf(order);
  const [form] = Form.useForm<CheckInValues>();
  const chosen = Form.useWatch('units', form);
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const keys = useIdempotencyKeys();
  const errors = useHandoverErrors(form, order, onClose);
  const checkIn = useCheckInOrder({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        keys.settle();
        void refreshOrder(queryClient, saved);
        notification.success({
          title: `Order ${saved.number} checked in.`,
          description: `The total for the time it was out is ${saved.total.currency} ${saved.total.amount}.`,
        });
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
    const data = {
      units: units.map(({ unit }, index) => {
        const note = values[index]?.note?.trim();
        return {
          assetId: unit.assetId,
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

  const anyDamaged = chosen?.some((unit) => unit?.condition === 'Damaged') ?? false;

  return (
    <Modal
      open
      title={`Check in order ${order.number}`}
      okText="Check in"
      confirmLoading={checkIn.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
      width={640}
    >
      <Typography.Paragraph type="secondary">
        The order is priced again for the time it was actually out.
      </Typography.Paragraph>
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
        initialValues={{ units: units.map(() => ({ condition: 'Good' })) }}
        onFinish={send}
      >
        {units.map(({ line, unit }, index) => {
          const label = `${unit.assetTag} ${line.sku} ${line.productName}`;
          const damaged = chosen?.[index]?.condition === 'Damaged';
          return (
            <div key={unit.assetId} role="group" aria-label={label}>
              <Typography.Text strong>{label}</Typography.Text>
              <Form.Item label="Condition" name={['units', index, 'condition']}>
                <Radio.Group options={conditionOptions} />
              </Form.Item>
              <Form.Item
                label={damaged ? 'What is damaged' : 'Note (optional)'}
                name={['units', index, 'note']}
                dependencies={[['units', index, 'condition']]}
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

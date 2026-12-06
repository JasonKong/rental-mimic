import { useQueryClient } from '@tanstack/react-query';
import { Alert, App, Button, Form, Input, Modal, Typography } from 'antd';
import { useCheckOutOrder } from '../../api/endpoints/orders/orders';
import type { OrderResponse } from '../../api/model';
import { useIdempotencyKeys } from '../../app/idempotency';
import { assetStatusLabels } from '../assets/assetStatus';
import { refreshOrder } from './orderCache';
import { assetTagPattern, normalizeTag, unitsOf, useHandoverErrors } from './handover';

interface CheckOutValues {
  units: { assetTag?: string }[];
}

/**
 * Checks a reserved order out: staff scan or type the tag of each unit that goes out, one box per
 * allocated unit. The allocated tag confirms the unit; another tag of the same product swaps that
 * unit in, which the API checks. A scanner's Enter moves to the next box, and on the last one
 * sends the form.
 */
export function CheckOutDialog({ order, onClose }: { order: OrderResponse; onClose: () => void }) {
  const units = unitsOf(order);
  const [form] = Form.useForm<CheckOutValues>();
  const typed = Form.useWatch('units', form);
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const keys = useIdempotencyKeys();
  const errors = useHandoverErrors(form, order, onClose);
  const checkOut = useCheckOutOrder({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        keys.settle();
        void refreshOrder(queryClient, saved);
        notification.success({ title: `Order ${saved.number} checked out.` });
        onClose();
      },
      onError: (error) => {
        keys.settle(error);
        errors.handle(error);
      },
    },
  });

  const send = ({ units: values }: CheckOutValues) => {
    errors.clearProblem();
    const data = {
      units: units.map(({ unit }, index) => ({
        assetId: unit.assetId,
        assetTag: normalizeTag(values[index]?.assetTag),
      })),
    };
    checkOut.mutate({
      id: order.id,
      data,
      headers: {
        'If-Match': `"${order.version}"`,
        'Idempotency-Key': keys.keyFor({ version: order.version, data }),
      },
    });
  };

  return (
    <Modal
      open
      title={`Check out order ${order.number}`}
      okText="Check out"
      confirmLoading={checkOut.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
      width={640}
    >
      <Typography.Paragraph type="secondary">
        Scan or type the tag of each unit that goes out. A different unit of the same product goes
        out in place of the one allocated.
      </Typography.Paragraph>
      {errors.problem && (
        <Alert
          type="error"
          showIcon
          title={errors.problem.title}
          description={errors.problem.detail}
          style={{ marginBottom: 16 }}
        />
      )}
      <Form<CheckOutValues> form={form} name="checkOut" layout="vertical" onFinish={send}>
        {units.map(({ line, unit }, index) => {
          const tag = normalizeTag(typed?.[index]?.assetTag);
          const swaps = assetTagPattern.test(tag) && tag !== unit.assetTag;
          const label = `${line.sku} ${line.productName}, allocated ${unit.assetTag}`;
          return (
            <div key={unit.assetId} role="group" aria-label={label}>
              <Typography.Text strong>{label}</Typography.Text>
              {unit.assetStatus !== 'InService' && (
                <Typography.Paragraph type="warning" style={{ marginBottom: 4 }}>
                  {unit.assetTag} is {assetStatusLabels[unit.assetStatus].toLowerCase()}: scan
                  another unit of this product.
                </Typography.Paragraph>
              )}
              <Form.Item
                label="Tag"
                name={['units', index, 'assetTag']}
                normalize={(value?: string) => value?.toUpperCase()}
                extra={swaps ? `${tag} goes out in place of ${unit.assetTag}.` : undefined}
                rules={[
                  { required: true, whitespace: true, message: 'Scan or type the tag.' },
                  {
                    validator: (_, value?: string) =>
                      !value?.trim() || assetTagPattern.test(normalizeTag(value))
                        ? Promise.resolve()
                        : Promise.reject(
                            new Error(
                              'Use three capital letters, a hyphen and four digits, such as EXC-0042.',
                            ),
                          ),
                  },
                  ({ getFieldValue }) => ({
                    validator: (_, value?: string) => {
                      const all =
                        (getFieldValue('units') as CheckOutValues['units'] | undefined) ?? [];
                      const mine = normalizeTag(value);
                      const first = all.findIndex(
                        (other) => normalizeTag(other?.assetTag) === mine,
                      );
                      const repeated = mine !== '' && first !== -1 && first < index;
                      return repeated
                        ? Promise.reject(new Error('This tag is already listed.'))
                        : Promise.resolve();
                    },
                  }),
                ]}
              >
                <Input
                  placeholder={unit.assetTag}
                  autoComplete="off"
                  onPressEnter={(event) => {
                    event.preventDefault();
                    if (index < units.length - 1) {
                      form.focusField(['units', index + 1, 'assetTag']);
                    } else {
                      form.submit();
                    }
                  }}
                />
              </Form.Item>
            </div>
          );
        })}
      </Form>
      <Button
        type="link"
        style={{ padding: 0 }}
        onClick={() =>
          form.setFieldsValue({ units: units.map(({ unit }) => ({ assetTag: unit.assetTag })) })
        }
      >
        Use the allocated tags
      </Button>
    </Modal>
  );
}

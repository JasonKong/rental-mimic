import { useQueryClient } from '@tanstack/react-query';
import { App, Form, Input, InputNumber, Modal, Select } from 'antd';
import { useCreateRegion, useUpdateRegion } from '../../api/endpoints/regions/regions';
import { Currency, type RegionResponse } from '../../api/model';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateRegions, regionRules } from './regionRules';

interface RegionFormValues {
  code: string;
  name: string;
  currency: Currency;
  taxRate: number;
}

const currencyOptions = Object.values(Currency).map((currency) => ({
  value: currency,
  label: currency,
}));

/** Creates a region, or edits `region`. The code is set once, when the region is created. */
export function RegionFormModal({
  region,
  onClose,
}: {
  region?: RegionResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<RegionFormValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const mutation = {
    meta: { handlesErrors: true },
    onError: (error: unknown) => handleFormError(error),
    onSuccess: (saved: RegionResponse) => {
      void invalidateRegions(queryClient);
      notification.success({ title: `Region ${saved.code} saved.` });
      onClose();
    },
  };
  const create = useCreateRegion({ mutation });
  const update = useUpdateRegion({ mutation });

  return (
    <Modal
      open
      title={region ? `Edit ${region.name}` : 'New region'}
      okText="Save"
      confirmLoading={create.isPending || update.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
    >
      <Form
        form={form}
        layout="vertical"
        initialValues={region}
        onFinish={({ code, name, currency, taxRate }) => {
          if (region) {
            update.mutate({ id: region.id, data: { name, currency, taxRate } });
          } else {
            create.mutate({ data: { code, name, currency, taxRate } });
          }
        }}
      >
        <Form.Item
          label="Code"
          name="code"
          rules={region ? [] : regionRules.code}
          normalize={(value?: string) => value?.toUpperCase()}
          extra={region ? 'A region code never changes.' : 'Three capital letters, such as NTH.'}
        >
          <Input disabled={region !== undefined} maxLength={3} />
        </Form.Item>
        <Form.Item label="Name" name="name" rules={regionRules.name}>
          <Input />
        </Form.Item>
        <Form.Item label="Currency" name="currency" rules={regionRules.currency}>
          <Select options={currencyOptions} placeholder="Choose a currency" />
        </Form.Item>
        <Form.Item
          label="Tax rate"
          name="taxRate"
          rules={regionRules.taxRate}
          extra="A fraction: 0.15 is 15 %."
        >
          <InputNumber step={0.01} style={{ width: 160 }} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

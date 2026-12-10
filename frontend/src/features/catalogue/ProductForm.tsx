import { DeleteOutlined, PlusOutlined } from '@ant-design/icons';
import { Button, Form, Input, InputNumber, Select, Space, Switch, type FormInstance } from 'antd';
import type { CategoryTreeNode, ProductSpec } from '../../api/model';
import { slugRules } from '../../app/formRules';
import {
  maxServiceIntervalDays,
  maxServiceMinutes,
  maxSpecs,
  maxTurnaroundMinutes,
  productRules,
} from './productRules';

export interface ProductFormValues {
  sku: string;
  name: string;
  slug: string;
  description: string;
  categoryId: number;
  turnaroundMinutes: number;
  serviceIntervalDays: number | null;
  serviceMinutes: number;
  specs: ProductSpec[];
  isActive: boolean;
}

/** Subcategories, grouped under their top-level category: products belong to subcategories. */
function categoryOptions(categories: CategoryTreeNode[] | undefined) {
  return (categories ?? []).map((top) => ({
    label: top.name,
    title: top.name,
    options: top.children.map((sub) => ({ value: sub.id, label: sub.name })),
  }));
}

/** The fields of a product. `mode` "edit" adds whether it is active. */
export function ProductForm({
  form,
  mode,
  initialValues,
  categories,
  saving,
  onFinish,
}: {
  form: FormInstance<ProductFormValues>;
  mode: 'create' | 'edit';
  initialValues?: Partial<ProductFormValues>;
  categories: CategoryTreeNode[] | undefined;
  saving: boolean;
  onFinish: (values: ProductFormValues) => void;
}) {
  return (
    <Form<ProductFormValues>
      form={form}
      layout="vertical"
      style={{ maxWidth: 640 }}
      initialValues={{
        description: '',
        turnaroundMinutes: 60,
        serviceIntervalDays: null,
        serviceMinutes: 1440,
        specs: [],
        ...initialValues,
      }}
      onFinish={onFinish}
    >
      <Form.Item
        label="SKU"
        name="sku"
        rules={productRules.sku}
        normalize={(value?: string) => value?.toUpperCase()}
        extra="Capital letters and digits, such as EXC-17. It can be changed later."
      >
        <Input maxLength={20} />
      </Form.Item>
      <Form.Item label="Name" name="name" rules={productRules.name}>
        <Input />
      </Form.Item>
      <Form.Item
        label="Slug"
        name="slug"
        rules={slugRules}
        extra={
          mode === 'create'
            ? "The product's name in storefront addresses. Leave it empty to make one from the name."
            : "The product's name in storefront addresses."
        }
      >
        <Input />
      </Form.Item>
      <Form.Item label="Category" name="categoryId" rules={productRules.categoryId}>
        <Select
          placeholder="Choose a subcategory"
          options={categoryOptions(categories)}
          showSearch={{ optionFilterProp: 'label' }}
        />
      </Form.Item>
      <Form.Item label="Description" name="description" rules={productRules.description}>
        <Input.TextArea rows={3} />
      </Form.Item>
      <Form.Item
        label="Turnaround (minutes)"
        name="turnaroundMinutes"
        rules={productRules.turnaroundMinutes}
        extra="How long a returned unit needs before it can go out again."
      >
        <InputNumber min={0} max={maxTurnaroundMinutes} precision={0} style={{ width: 160 }} />
      </Form.Item>
      <Form.Item
        label="Service every (days)"
        name="serviceIntervalDays"
        rules={productRules.serviceIntervalDays}
        extra="How often a unit is serviced. Leave it empty for no service schedule."
      >
        <InputNumber min={1} max={maxServiceIntervalDays} precision={0} style={{ width: 160 }} />
      </Form.Item>
      <Form.Item
        label="A service takes (minutes)"
        name="serviceMinutes"
        rules={productRules.serviceMinutes}
        extra="How long a service of one unit usually takes: the time suggested when booking one."
      >
        <InputNumber min={1} max={maxServiceMinutes} precision={0} style={{ width: 160 }} />
      </Form.Item>
      <Form.List name="specs">
        {(fields, { add, remove }) => (
          <Form.Item label="Specifications">
            {fields.map((field, index) => (
              <Space key={field.key} align="baseline" style={{ display: 'flex' }}>
                <Form.Item name={[field.name, 'name']} rules={productRules.specName}>
                  <Input placeholder="Name" aria-label={`Specification ${index + 1} name`} />
                </Form.Item>
                <Form.Item name={[field.name, 'value']} rules={productRules.specValue}>
                  <Input placeholder="Value" aria-label={`Specification ${index + 1} value`} />
                </Form.Item>
                <Button
                  icon={<DeleteOutlined />}
                  aria-label={`Remove specification ${index + 1}`}
                  onClick={() => remove(field.name)}
                />
              </Space>
            ))}
            <Button
              icon={<PlusOutlined />}
              disabled={fields.length >= maxSpecs}
              onClick={() => add({ name: '', value: '' })}
            >
              Add a specification
            </Button>
          </Form.Item>
        )}
      </Form.List>
      {mode === 'edit' && (
        <Form.Item label="Active" name="isActive" valuePropName="checked">
          <Switch />
        </Form.Item>
      )}
      <Button type="primary" htmlType="submit" loading={saving}>
        {mode === 'create' ? 'Create product' : 'Save'}
      </Button>
    </Form>
  );
}

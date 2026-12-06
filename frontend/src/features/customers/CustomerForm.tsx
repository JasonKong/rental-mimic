import { Button, Col, Form, Input, InputNumber, Radio, Row, Switch, type FormInstance } from 'antd';
import { CustomerType } from '../../api/model';
import { customerRules, customerTypeOptions, maxDiscountPercent } from './customerRules';

/** The customer form's fields. The code comes from the database. */
export interface CustomerFormValues {
  name: string;
  type: CustomerType;
  email?: string | null;
  phone?: string | null;
  discountPercent: number;
  isActive: boolean;
}

interface CustomerFormProps {
  form: FormInstance<CustomerFormValues>;
  mode: 'create' | 'edit';
  initialValues: Partial<CustomerFormValues>;
  /** Only admins give or change a discount; everyone else sees it. */
  canEditDiscount: boolean;
  saving: boolean;
  onFinish: (values: CustomerFormValues) => void;
}

/** The details of a customer, for adding one and for changing it. */
export function CustomerForm({
  form,
  mode,
  initialValues,
  canEditDiscount,
  saving,
  onFinish,
}: CustomerFormProps) {
  const type = Form.useWatch('type', form) ?? initialValues.type;
  const discountHelp = !canEditDiscount
    ? 'Only an admin can change a discount.'
    : type === CustomerType.WalkIn
      ? 'Only account customers have a discount.'
      : `0 to ${maxDiscountPercent} %, for account customers.`;

  return (
    <Form
      form={form}
      layout="vertical"
      initialValues={initialValues}
      onFinish={onFinish}
      onValuesChange={(changed: Partial<CustomerFormValues>) => {
        // An admin turning an account into a walk-in clears its discount, as the rules need.
        if (changed.type === CustomerType.WalkIn && canEditDiscount) {
          form.setFieldValue('discountPercent', 0);
        }
      }}
      style={{ maxWidth: 720 }}
    >
      <Row gutter={16}>
        <Col xs={24} sm={14}>
          <Form.Item label="Name" name="name" rules={customerRules.name}>
            <Input />
          </Form.Item>
        </Col>
        <Col xs={24} sm={10}>
          <Form.Item label="Type" name="type" rules={customerRules.type}>
            <Radio.Group options={customerTypeOptions} optionType="button" />
          </Form.Item>
        </Col>
        <Col xs={24} sm={14}>
          <Form.Item label="Email" name="email" rules={customerRules.email} dependencies={['type']}>
            <Input type="email" />
          </Form.Item>
        </Col>
        <Col xs={24} sm={10}>
          <Form.Item label="Phone" name="phone" rules={customerRules.phone} dependencies={['type']}>
            <Input />
          </Form.Item>
        </Col>
        <Col xs={24} sm={10}>
          <Form.Item
            label="Discount"
            name="discountPercent"
            rules={customerRules.discountPercent}
            dependencies={['type']}
            extra={discountHelp}
          >
            {/* No min or max: they would clamp a wrong value instead of showing the rule. */}
            <InputNumber
              suffix="%"
              disabled={!canEditDiscount || type === CustomerType.WalkIn}
              style={{ width: 160 }}
            />
          </Form.Item>
        </Col>
        {mode === 'edit' && (
          <Col xs={24} sm={14}>
            <Form.Item
              label="Active"
              name="isActive"
              valuePropName="checked"
              extra="An inactive customer keeps its history and cannot be chosen for new orders."
            >
              <Switch />
            </Form.Item>
          </Col>
        )}
      </Row>
      <Button type="primary" htmlType="submit" loading={saving}>
        {mode === 'create' ? 'Add customer' : 'Save customer'}
      </Button>
    </Form>
  );
}

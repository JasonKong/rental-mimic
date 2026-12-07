import { Button, Col, Form, Input, Row, Select, Switch, type FormInstance } from 'antd';
import { useMemo } from 'react';
import type { RegionResponse } from '../../api/model';
import { slugRules } from '../../app/formRules';
import { branchRules, timeZoneOptions } from './branchRules';

/** The branch form's fields. The code is set once, when the branch is created. */
export interface BranchFormValues {
  code: string;
  name: string;
  slug: string;
  regionId: number;
  timeZoneId: string;
  addressLine: string;
  city: string;
  postcode: string;
  phone: string;
  isActive: boolean;
}

interface BranchDetailsFormProps {
  form: FormInstance<BranchFormValues>;
  mode: 'create' | 'edit';
  initialValues?: Partial<BranchFormValues>;
  regions: RegionResponse[] | undefined;
  saving: boolean;
  onFinish: (values: BranchFormValues) => void;
}

/** The details of a branch, for creating one and for editing it. */
export function BranchDetailsForm({
  form,
  mode,
  initialValues,
  regions,
  saving,
  onFinish,
}: BranchDetailsFormProps) {
  const currentZone = initialValues?.timeZoneId;
  const zones = useMemo(() => timeZoneOptions(currentZone), [currentZone]);
  const regionOptions = regions?.map((region) => ({ value: region.id, label: region.name }));

  return (
    <Form
      form={form}
      layout="vertical"
      initialValues={initialValues}
      onFinish={onFinish}
      style={{ maxWidth: 720 }}
    >
      <Row gutter={16}>
        <Col xs={24} sm={8}>
          <Form.Item
            label="Code"
            name="code"
            rules={mode === 'create' ? branchRules.code : []}
            normalize={(value?: string) => value?.toUpperCase()}
            extra={mode === 'edit' ? 'A branch code never changes.' : 'Such as AKL01.'}
          >
            <Input disabled={mode === 'edit'} maxLength={5} />
          </Form.Item>
        </Col>
        <Col xs={24} sm={16}>
          <Form.Item label="Name" name="name" rules={branchRules.name}>
            <Input />
          </Form.Item>
        </Col>
        <Col xs={24} sm={12}>
          <Form.Item label="Region" name="regionId" rules={branchRules.regionId}>
            <Select
              options={regionOptions}
              loading={regions === undefined}
              placeholder="Choose a region"
            />
          </Form.Item>
        </Col>
        <Col xs={24} sm={12}>
          <Form.Item label="Time zone" name="timeZoneId" rules={branchRules.timeZoneId}>
            <Select
              options={zones}
              showSearch={{ optionFilterProp: 'label' }}
              placeholder="Search, such as Auckland"
            />
          </Form.Item>
        </Col>
        <Col span={24}>
          <Form.Item label="Street address" name="addressLine" rules={branchRules.addressLine}>
            <Input />
          </Form.Item>
        </Col>
        <Col xs={24} sm={12}>
          <Form.Item label="City" name="city" rules={branchRules.city}>
            <Input />
          </Form.Item>
        </Col>
        <Col xs={12} sm={6}>
          <Form.Item label="Postcode" name="postcode" rules={branchRules.postcode}>
            <Input />
          </Form.Item>
        </Col>
        <Col xs={12} sm={6}>
          <Form.Item label="Phone" name="phone" rules={branchRules.phone}>
            <Input />
          </Form.Item>
        </Col>
        <Col xs={24} sm={12}>
          <Form.Item
            label="Slug"
            name="slug"
            rules={slugRules}
            extra={
              mode === 'create'
                ? "The branch's name in storefront addresses. Leave it empty to make one from the name."
                : "The branch's name in storefront addresses."
            }
          >
            <Input />
          </Form.Item>
        </Col>
        {mode === 'edit' && (
          <Col span={24}>
            <Form.Item label="Active" name="isActive" valuePropName="checked">
              <Switch />
            </Form.Item>
          </Col>
        )}
      </Row>
      <Button type="primary" htmlType="submit" loading={saving}>
        {mode === 'create' ? 'Create branch' : 'Save details'}
      </Button>
    </Form>
  );
}

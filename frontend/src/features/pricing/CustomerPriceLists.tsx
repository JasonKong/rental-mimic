import { PlusOutlined } from '@ant-design/icons';
import { useQueryClient } from '@tanstack/react-query';
import { App, Button, Flex, Form, Input, Modal, Select, Typography } from 'antd';
import { useState } from 'react';
import { useNavigate } from 'react-router';
import {
  getGetPriceListQueryKey,
  useCreatePriceList,
  useListPriceLists,
} from '../../api/endpoints/pricing/pricing';
import type { Currency, CustomerResponse, PriceListSummary } from '../../api/model';
import { requiredText } from '../../app/formRules';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { CopyPriceListModal } from './CopyPriceListModal';
import { PriceListTable } from './PriceListsPage';
import { invalidatePriceLists } from './pricingCache';

/**
 * An account customer's own price lists (M9), on its page: everyone reads them, and an admin
 * starts one, or a new version of one, while the customer is active.
 */
export function CustomerPriceLists({ customer }: { customer: CustomerResponse }) {
  const me = useSession();
  const lists = useListPriceLists({ customerId: customer.id });
  const [starting, setStarting] = useState(false);
  const [copying, setCopying] = useState<PriceListSummary>();

  return (
    <section aria-label="Price lists" style={{ marginTop: 24 }}>
      <Flex justify="space-between" align="center">
        <Typography.Title level={4}>Price lists</Typography.Title>
        {isAdmin(me) && customer.isActive && (
          <Button icon={<PlusOutlined />} onClick={() => setStarting(true)}>
            Start a price list
          </Button>
        )}
      </Flex>
      <Typography.Paragraph type="secondary">
        The customer&apos;s own rates, in NZD or AUD. On a quote, they price the products they list
        before the regional or default list, without the customer&apos;s discount.
      </Typography.Paragraph>
      <PriceListTable
        lists={lists.data}
        loading={lists.isFetching}
        owner="none"
        emptyText="This customer has no price list of its own."
        onCopy={setCopying}
      />
      {starting && (
        <NewCustomerPriceListModal customer={customer} onClose={() => setStarting(false)} />
      )}
      {copying && <CopyPriceListModal source={copying} onClose={() => setCopying(undefined)} />}
    </section>
  );
}

interface NewListValues {
  name: string;
  currency: Currency;
  validFrom: string;
}

/** Starts an empty list for one customer; its rates are added on the list's page. */
function NewCustomerPriceListModal({
  customer,
  onClose,
}: {
  customer: CustomerResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<NewListValues>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const create = useCreatePriceList({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error: unknown) => handleFormError(error),
      onSuccess: (created) => {
        void invalidatePriceLists(queryClient);
        queryClient.setQueryData(getGetPriceListQueryKey(created.id), created);
        notification.success({ title: `Price list ${created.name} created.` });
        onClose();
        void navigate(`/price-lists/${created.id}`);
      },
    },
  });

  return (
    <Modal
      open
      title={`New price list for ${customer.name}`}
      okText="Create list"
      confirmLoading={create.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
    >
      <Form
        form={form}
        name="newPriceList"
        layout="vertical"
        initialValues={{ currency: 'NZD' }}
        onFinish={({ name, currency, validFrom }) =>
          create.mutate({ data: { name, currency, validFrom, customerId: customer.id } })
        }
      >
        <Form.Item label="Name" name="name" rules={requiredText('Enter a name.', 100)}>
          <Input placeholder={`Such as ${customer.name} 2027`} />
        </Form.Item>
        <Form.Item
          label="Currency"
          name="currency"
          extra="It prices quotes at branches in this currency."
          rules={[{ required: true, message: 'Choose NZD or AUD.' }]}
        >
          <Select
            options={[
              { value: 'NZD', label: 'NZD' },
              { value: 'AUD', label: 'AUD' },
            ]}
          />
        </Form.Item>
        <Form.Item
          label="Valid from"
          name="validFrom"
          extra="It starts empty: add the products and rates on its page."
          rules={[{ required: true, message: 'Choose a date.' }]}
        >
          <Input type="date" />
        </Form.Item>
      </Form>
    </Modal>
  );
}

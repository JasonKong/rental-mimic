import { useQueryClient } from '@tanstack/react-query';
import { App, Card, Flex, Form, Skeleton, Tag, Typography } from 'antd';
import { Link, useParams } from 'react-router';
import {
  getGetCustomerQueryKey,
  useGetCustomer,
  useUpdateCustomer,
} from '../../api/endpoints/customers/customers';
import type { CustomerResponse } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { formatPercent } from '../../app/format';
import { readId } from '../../app/listParams';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { CustomerPriceLists } from '../pricing/CustomerPriceLists';
import { invalidateCustomerLists } from './customerCache';
import { CustomerForm, type CustomerFormValues } from './CustomerForm';
import { OnlineLogin } from './OnlineLogin';
import { customerTypeLabels, optionalText } from './customerRules';

/** One customer. Every signed-in user changes customers; only admins change the discount. */
export function CustomerPage() {
  const id = readId(useParams().id ?? null);
  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <Customer key={id} id={id} />;
}

function Customer({ id }: { id: number }) {
  const customer = useGetCustomer(id, { query: { meta: { handlesErrors: true } } });

  if (customer.isPending) {
    return <Skeleton active />;
  }

  if (customer.isError) {
    return <ErrorResult error={customer.error} />;
  }

  const data = customer.data;
  return (
    <Card>
      <Link to="/customers">All customers</Link>
      <Flex align="center" gap="small">
        <Typography.Title level={3}>
          {data.code} {data.name}
        </Typography.Title>
        {!data.isActive && <Tag>Inactive</Tag>}
      </Flex>
      <Typography.Paragraph type="secondary">
        {customerTypeLabels[data.type]} customer
        {data.discountPercent > 0 && `, ${formatPercent(data.discountPercent)} discount`}
      </Typography.Paragraph>
      {/* A new version (saved here, or reloaded after a conflict) starts the form afresh. */}
      <EditCustomer key={data.version} customer={data} />
      <OnlineLogin customer={data} />
      {data.type === 'Account' && <CustomerPriceLists customer={data} />}
    </Card>
  );
}

function EditCustomer({ customer }: { customer: CustomerResponse }) {
  const me = useSession();
  const [form] = Form.useForm<CustomerFormValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const update = useUpdateCustomer({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void invalidateCustomerLists(queryClient);
        queryClient.setQueryData(getGetCustomerQueryKey(saved.id), saved);
        notification.success({ title: `Customer ${saved.code} saved.` });
      },
      onError: (error) => {
        if (error.code !== 'STALE_VERSION') {
          handleFormError(error);
          return;
        }

        notification.warning({
          title: 'Someone else changed this customer.',
          description: 'The form now shows their version. Make your change again and save.',
        });
        void queryClient.invalidateQueries({ queryKey: getGetCustomerQueryKey(customer.id) });
      },
    },
  });

  return (
    <CustomerForm
      form={form}
      mode="edit"
      initialValues={customer}
      canEditDiscount={isAdmin(me)}
      saving={update.isPending}
      onFinish={({ name, type, email, phone, discountPercent, isActive }) =>
        update.mutate({
          id: customer.id,
          data: {
            name,
            type,
            email: optionalText(email),
            phone: optionalText(phone),
            discountPercent,
            isActive,
          },
          headers: { 'If-Match': `"${customer.version}"` },
        })
      }
    />
  );
}

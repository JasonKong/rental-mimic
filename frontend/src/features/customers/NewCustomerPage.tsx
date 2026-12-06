import { useQueryClient } from '@tanstack/react-query';
import { App, Card, Form, Typography } from 'antd';
import { Link, useNavigate } from 'react-router';
import { getGetCustomerQueryKey, useCreateCustomer } from '../../api/endpoints/customers/customers';
import { CustomerType } from '../../api/model';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateCustomerLists } from './customerCache';
import { optionalText } from './customerRules';
import { CustomerForm, type CustomerFormValues } from './CustomerForm';

/** Every signed-in user adds customers; only an admin gives one a discount. */
export function NewCustomerPage() {
  const me = useSession();
  const [form] = Form.useForm<CustomerFormValues>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const create = useCreateCustomer({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error: unknown) => handleFormError(error),
      onSuccess: (customer) => {
        void invalidateCustomerLists(queryClient);
        queryClient.setQueryData(getGetCustomerQueryKey(customer.id), customer);
        notification.success({ title: `Customer ${customer.code} added.` });
        void navigate(`/customers/${customer.id}`);
      },
    },
  });

  return (
    <Card>
      <Link to="/customers">All customers</Link>
      <Typography.Title level={3}>New customer</Typography.Title>
      <CustomerForm
        form={form}
        mode="create"
        initialValues={{ type: CustomerType.WalkIn, discountPercent: 0 }}
        canEditDiscount={isAdmin(me)}
        saving={create.isPending}
        onFinish={({ name, type, email, phone, discountPercent }) =>
          create.mutate({
            data: {
              name,
              type,
              email: optionalText(email),
              phone: optionalText(phone),
              discountPercent,
            },
          })
        }
      />
    </Card>
  );
}

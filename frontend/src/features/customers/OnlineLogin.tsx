import { useQueryClient } from '@tanstack/react-query';
import { App, Button, Flex, Popconfirm, Tag, Typography } from 'antd';
import {
  getGetCustomerQueryKey,
  useLockCustomerLogin,
  useUnlockCustomerLogin,
} from '../../api/endpoints/customers/customers';
import type { CustomerLoginStatus, CustomerResponse } from '../../api/model';
import { canManageCustomerLogins } from '../../app/permissions';
import { useSession } from '../../app/session';

const statuses: Record<CustomerLoginStatus, { tag: string; color?: string; text: string }> = {
  Active: {
    tag: 'Active',
    color: 'green',
    text: 'The customer signs in to the storefront with it.',
  },
  Locked: {
    tag: 'Locked',
    color: 'orange',
    text: 'Locked by staff: the customer cannot sign in until it is unlocked.',
  },
  Closed: {
    tag: 'Closed',
    text: 'The customer closed the account on the storefront. Opening it again lets them sign in.',
  },
};

/**
 * The customer's login on the storefront (M12): its email and whether it is active, locked or
 * closed. Admins and region managers lock it, which signs the customer out, and unlock it.
 */
export function OnlineLogin({ customer }: { customer: CustomerResponse }) {
  const me = useSession();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const saved = (message: string) => (result: CustomerResponse) => {
    queryClient.setQueryData(getGetCustomerQueryKey(result.id), result);
    notification.success({ title: message });
  };
  const lock = useLockCustomerLogin({
    mutation: { onSuccess: saved('The online login is locked.') },
  });
  const unlock = useUnlockCustomerLogin({
    mutation: { onSuccess: saved('The customer can sign in again.') },
  });
  const login = customer.onlineLogin;

  return (
    <section aria-label="Online login" style={{ marginTop: 24 }}>
      <Typography.Title level={4}>Online login</Typography.Title>
      {login === null ? (
        <Typography.Paragraph type="secondary">
          This customer has no login on the storefront.
        </Typography.Paragraph>
      ) : (
        <>
          <Flex align="center" gap="small" wrap>
            <Typography.Text>{login.email}</Typography.Text>
            <Tag color={statuses[login.status].color}>{statuses[login.status].tag}</Tag>
            {canManageCustomerLogins(me) &&
              (login.status === 'Active' ? (
                <Popconfirm
                  title="Lock this online login?"
                  description="The customer is signed out and cannot sign in until it is unlocked."
                  okText="Lock"
                  okButtonProps={{ danger: true }}
                  onConfirm={() => lock.mutate({ id: customer.id })}
                >
                  <Button danger loading={lock.isPending}>
                    Lock
                  </Button>
                </Popconfirm>
              ) : (
                <Button
                  loading={unlock.isPending}
                  onClick={() => unlock.mutate({ id: customer.id })}
                >
                  {login.status === 'Closed' ? 'Open again' : 'Unlock'}
                </Button>
              ))}
          </Flex>
          <Typography.Paragraph type="secondary" style={{ marginTop: 8 }}>
            {statuses[login.status].text}
          </Typography.Paragraph>
        </>
      )}
    </section>
  );
}

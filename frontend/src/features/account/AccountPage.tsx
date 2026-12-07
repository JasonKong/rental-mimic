import { App, Card, Descriptions, Form, Input, Button, Typography } from 'antd';
import { useChangePassword } from '../../api/endpoints/auth/auth';
import { roleLabels, useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { passwordHint, passwordRules } from '../users/userRules';
import { TwoFactorSettings } from './TwoFactorSettings';

interface ChangePasswordValues {
  currentPassword: string;
  newPassword: string;
  confirmPassword: string;
}

/** The signed-in user's own account: who they are, a new password, and two-factor sign-in. */
export function AccountPage() {
  const me = useSession();
  return (
    <Card>
      <Typography.Title level={3}>Your account</Typography.Title>
      <Descriptions
        column={1}
        size="small"
        style={{ marginBottom: 24, maxWidth: 480 }}
        items={[
          { key: 'name', label: 'Name', children: me.displayName },
          { key: 'email', label: 'Email', children: me.email },
          { key: 'role', label: 'Role', children: roleLabels[me.role] },
        ]}
      />
      <ChangePassword />
      <TwoFactorSettings />
    </Card>
  );
}

function ChangePassword() {
  const [form] = Form.useForm<ChangePasswordValues>();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const change = useChangePassword({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error) => handleFormError(error),
      onSuccess: () => {
        form.resetFields();
        notification.success({
          title: 'Your password is changed.',
          description: 'You stay signed in here; your other sessions end at their next request.',
        });
      },
    },
  });

  return (
    <Card size="small" title="Change your password" style={{ maxWidth: 480 }}>
      <Form
        form={form}
        layout="vertical"
        onFinish={({ currentPassword, newPassword }) =>
          change.mutate({ data: { currentPassword, newPassword } })
        }
      >
        <Form.Item
          label="Current password"
          name="currentPassword"
          rules={[{ required: true, message: 'Enter your current password.' }]}
        >
          <Input.Password autoComplete="current-password" />
        </Form.Item>
        <Form.Item
          label="New password"
          name="newPassword"
          rules={passwordRules}
          extra={passwordHint}
        >
          <Input.Password autoComplete="new-password" />
        </Form.Item>
        <Form.Item
          label="New password again"
          name="confirmPassword"
          dependencies={['newPassword']}
          rules={[
            { required: true, message: 'Enter the new password again.' },
            ({ getFieldValue }) => ({
              validator: (_, value?: string) =>
                !value || value === getFieldValue('newPassword')
                  ? Promise.resolve()
                  : Promise.reject(new Error('The two passwords are not the same.')),
            }),
          ]}
        >
          <Input.Password autoComplete="new-password" />
        </Form.Item>
        <Button type="primary" htmlType="submit" loading={change.isPending}>
          Change password
        </Button>
      </Form>
    </Card>
  );
}

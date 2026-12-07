import { useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Card,
  Descriptions,
  Flex,
  Form,
  Input,
  Modal,
  Popconfirm,
  Select,
  Skeleton,
  Space,
  Tag,
  Typography,
} from 'antd';
import { useState } from 'react';
import { Link, useParams } from 'react-router';
import {
  getGetUserQueryKey,
  useDisableUser,
  useEnableUser,
  useGetUser,
  useResetUserTwoFactor,
  useSetUserPassword,
  useUpdateUser,
} from '../../api/endpoints/users/users';
import type { UserResponse, UserRole } from '../../api/model';
import { ErrorResult, ForbiddenPage, NotFoundPage } from '../../app/ErrorPages';
import { readId } from '../../app/listParams';
import { isAdmin } from '../../app/permissions';
import { roleLabels, useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { UserPlaceFields } from './UserPlaceFields';
import {
  afterUserSaved,
  passwordHint,
  passwordRules,
  placeFor,
  placeOf,
  roleOptions,
  userRules,
} from './userRules';

/**
 * One user, for admins: their name, role and place, whether they may sign in, and a new
 * password. An admin cannot change their own role or disable themselves.
 */
export function UserPage() {
  const me = useSession();
  const id = readId(useParams().id ?? null);
  if (!isAdmin(me)) {
    return <ForbiddenPage />;
  }

  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <User key={id} id={id} />;
}

function User({ id }: { id: number }) {
  const me = useSession();
  const user = useGetUser(id, { query: { meta: { handlesErrors: true } } });

  if (user.isPending) {
    return <Skeleton active />;
  }

  if (user.isError) {
    return <ErrorResult error={user.error} />;
  }

  const data = user.data;
  const self = data.id === me.id;
  return (
    <Card>
      <Link to="/users">All users</Link>
      <Flex align="center" gap="small">
        <Typography.Title level={3}>{data.displayName}</Typography.Title>
        {data.isActive ? <Tag color="green">Active</Tag> : <Tag>Disabled</Tag>}
        {data.isLockedOut && <Tag color="orange">Locked out</Tag>}
        {self && <Tag color="blue">You</Tag>}
      </Flex>
      <Descriptions
        column={1}
        size="small"
        style={{ marginBottom: 24, maxWidth: 480 }}
        items={[
          { key: 'email', label: 'Email', children: data.email },
          {
            key: 'role',
            label: 'Role',
            children: [roleLabels[data.role], placeOf(data)].filter(Boolean).join(', '),
          },
          {
            key: 'twoFactor',
            label: 'Two-factor sign-in',
            children: data.twoFactorEnabled ? 'On' : 'Off',
          },
        ]}
      />
      {/* A new version (saved here, or reloaded after a conflict) starts the form afresh. */}
      <EditUser key={data.version} user={data} self={self} />
      <UserAccess user={data} self={self} />
    </Card>
  );
}

interface EditUserValues {
  displayName: string;
  role: UserRole;
  homeBranchId?: number | null;
  regionId?: number | null;
}

function EditUser({ user, self }: { user: UserResponse; self: boolean }) {
  const me = useSession();
  const [form] = Form.useForm<EditUserValues>();
  const role = Form.useWatch('role', form) ?? user.role;
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const update = useUpdateUser({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        afterUserSaved(queryClient, saved, me.id);
        notification.success({ title: `${saved.displayName} saved.` });
      },
      onError: (error) => {
        if (error.code !== 'STALE_VERSION') {
          handleFormError(error);
          return;
        }

        notification.warning({
          title: 'Someone else changed this user.',
          description: 'The form now shows their version. Make your change again and save.',
        });
        void queryClient.invalidateQueries({ queryKey: getGetUserQueryKey(user.id) });
      },
    },
  });

  return (
    <Form
      form={form}
      layout="vertical"
      style={{ maxWidth: 480 }}
      initialValues={user}
      onFinish={({ displayName, role, homeBranchId, regionId }) =>
        update.mutate({
          id: user.id,
          data: {
            displayName: displayName.trim(),
            role,
            ...placeFor(role, homeBranchId, regionId),
          },
          headers: { 'If-Match': `"${user.version}"` },
        })
      }
    >
      <Form.Item label="Name" name="displayName" rules={userRules.displayName}>
        <Input />
      </Form.Item>
      <Form.Item
        label="Role"
        name="role"
        rules={userRules.role}
        extra={self ? 'You cannot change your own role.' : undefined}
      >
        <Select options={roleOptions} disabled={self} />
      </Form.Item>
      <UserPlaceFields role={role} />
      <Button type="primary" htmlType="submit" loading={update.isPending}>
        Save
      </Button>
    </Form>
  );
}

/**
 * Disabling, enabling, a new password and turning off two-factor sign-in: each ends or allows
 * the user's sessions at once.
 */
function UserAccess({ user, self }: { user: UserResponse; self: boolean }) {
  const me = useSession();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const [settingPassword, setSettingPassword] = useState(false);
  const saved = (message: string) => (result: UserResponse) => {
    afterUserSaved(queryClient, result, me.id);
    notification.success({ title: message });
  };
  const disable = useDisableUser({
    mutation: { onSuccess: saved(`${user.displayName} can no longer sign in.`) },
  });
  const enable = useEnableUser({
    mutation: { onSuccess: saved(`${user.displayName} can sign in again.`) },
  });
  const resetTwoFactor = useResetUserTwoFactor({
    mutation: {
      onSuccess: saved(`${user.displayName} now signs in with their password alone.`),
    },
  });

  return (
    <Card size="small" title="Access" style={{ marginTop: 24, maxWidth: 480 }}>
      <Space wrap>
        {user.isActive ? (
          <Popconfirm
            title={`Disable ${user.displayName}?`}
            description="They cannot sign in, and their open sessions end at their next request."
            okText="Disable"
            okButtonProps={{ danger: true }}
            onConfirm={() => disable.mutate({ id: user.id })}
            disabled={self}
          >
            <Button danger disabled={self} loading={disable.isPending}>
              Disable
            </Button>
          </Popconfirm>
        ) : (
          <Button loading={enable.isPending} onClick={() => enable.mutate({ id: user.id })}>
            Enable
          </Button>
        )}
        <Button onClick={() => setSettingPassword(true)}>Set a password</Button>
        {user.twoFactorEnabled && (
          <Popconfirm
            title="Turn off two-factor sign-in?"
            description={`For a lost device: ${user.displayName} signs in with the password alone and their open sessions end. They can turn it on again.`}
            okText="Turn off"
            okButtonProps={{ danger: true }}
            onConfirm={() => resetTwoFactor.mutate({ id: user.id })}
          >
            <Button loading={resetTwoFactor.isPending}>Turn off two-factor sign-in</Button>
          </Popconfirm>
        )}
      </Space>
      {self && (
        <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
          You cannot disable your own account. Change your own password on{' '}
          <Link to="/account">your account</Link>.
        </Typography.Paragraph>
      )}
      {settingPassword && (
        <SetPasswordModal user={user} onClose={() => setSettingPassword(false)} />
      )}
    </Card>
  );
}

function SetPasswordModal({ user, onClose }: { user: UserResponse; onClose: () => void }) {
  const me = useSession();
  const [form] = Form.useForm<{ password: string }>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const setPassword = useSetUserPassword({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error) => handleFormError(error),
      onSuccess: (saved) => {
        afterUserSaved(queryClient, saved, me.id);
        notification.success({
          title: `${saved.displayName} has a new password.`,
          description: 'Their open sessions end at their next request.',
        });
        onClose();
      },
    },
  });

  return (
    <Modal
      open
      title={`New password for ${user.displayName}`}
      okText="Set password"
      confirmLoading={setPassword.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
    >
      <Typography.Paragraph type="secondary">
        This signs {user.displayName} out everywhere and lifts a lockout. Give them the new password
        yourself.
      </Typography.Paragraph>
      <Form
        form={form}
        layout="vertical"
        onFinish={({ password }) => setPassword.mutate({ id: user.id, data: { password } })}
      >
        <Form.Item label="New password" name="password" rules={passwordRules} extra={passwordHint}>
          <Input.Password autoComplete="new-password" />
        </Form.Item>
      </Form>
    </Modal>
  );
}

import { useQueryClient } from '@tanstack/react-query';
import { App, Form, Input, Modal, Select } from 'antd';
import { useNavigate } from 'react-router';
import { useCreateUser } from '../../api/endpoints/users/users';
import type { UserRole } from '../../api/model';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { UserPlaceFields } from './UserPlaceFields';
import {
  afterUserSaved,
  passwordHint,
  passwordRules,
  placeFor,
  roleOptions,
  userRules,
} from './userRules';

interface NewUserValues {
  email: string;
  displayName: string;
  role: UserRole;
  homeBranchId?: number;
  regionId?: number;
  password: string;
}

/** A new user with a first password, which the admin gives them. Opens the user's page after. */
export function NewUserModal({ onClose }: { onClose: () => void }) {
  const me = useSession();
  const [form] = Form.useForm<NewUserValues>();
  const role = Form.useWatch('role', form);
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const create = useCreateUser({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error) => handleFormError(error),
      onSuccess: (saved) => {
        afterUserSaved(queryClient, saved, me.id);
        notification.success({ title: `${saved.displayName} can now sign in.` });
        onClose();
        void navigate(`/users/${saved.id}`);
      },
    },
  });

  return (
    <Modal
      open
      title="New user"
      okText="Create"
      confirmLoading={create.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
    >
      <Form
        form={form}
        layout="vertical"
        onFinish={({ email, displayName, role, homeBranchId, regionId, password }) =>
          create.mutate({
            data: {
              email: email.trim(),
              displayName: displayName.trim(),
              role,
              password,
              ...placeFor(role, homeBranchId, regionId),
            },
          })
        }
      >
        <Form.Item label="Name" name="displayName" rules={userRules.displayName}>
          <Input />
        </Form.Item>
        <Form.Item label="Email" name="email" rules={userRules.email}>
          <Input type="email" autoComplete="off" />
        </Form.Item>
        <Form.Item label="Role" name="role" rules={userRules.role}>
          <Select options={roleOptions} placeholder="Choose a role" />
        </Form.Item>
        <UserPlaceFields role={role} />
        <Form.Item
          label="First password"
          name="password"
          rules={passwordRules}
          extra={passwordHint}
        >
          <Input.Password autoComplete="new-password" />
        </Form.Item>
      </Form>
    </Modal>
  );
}

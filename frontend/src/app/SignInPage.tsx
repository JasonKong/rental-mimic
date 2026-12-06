import { useQueryClient } from '@tanstack/react-query';
import { Alert, Button, Card, Flex, Form, Input, Typography } from 'antd';
import { useState } from 'react';
import { useLocation, useNavigate, type Location } from 'react-router';
import { getGetMeQueryKey, useLogin } from '../api/endpoints/auth/auth';
import type { LoginRequest } from '../api/model';
import { describeError } from './errors';
import { useFormErrorHandler } from './useFormErrorHandler';

/** Problems the page shows itself: a wrong email or password, and too many attempts. */
const signInProblems = new Set(['INVALID_CREDENTIALS', 'TOO_MANY_REQUESTS']);

export function SignInPage() {
  const [form] = Form.useForm<LoginRequest>();
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();
  const handleFormError = useFormErrorHandler(form);
  const [failure, setFailure] = useState<ReturnType<typeof describeError> | null>(null);
  const from = (location.state as { from?: Location } | null)?.from;

  const login = useLogin({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (me) => {
        queryClient.setQueryData(getGetMeQueryKey(), me);
        void navigate(from ? `${from.pathname}${from.search}` : '/', { replace: true });
      },
      onError: (error) => {
        if (signInProblems.has(error.code)) {
          setFailure(describeError(error));
        } else {
          handleFormError(error);
        }
      },
    },
  });

  return (
    <Flex justify="center" align="center" style={{ minHeight: '100vh', padding: 16 }}>
      <Card style={{ width: 380 }}>
        <Typography.Title level={3}>Sign in</Typography.Title>
        <Typography.Paragraph type="secondary">rental-mimic back office</Typography.Paragraph>
        {failure && (
          <Alert
            type="error"
            showIcon
            title={failure.title}
            description={failure.detail}
            style={{ marginBottom: 16 }}
          />
        )}
        <Form
          form={form}
          layout="vertical"
          requiredMark={false}
          onFinish={(values) => {
            setFailure(null);
            login.mutate({ data: values });
          }}
        >
          <Form.Item
            label="Email"
            name="email"
            rules={[
              { required: true, message: 'Enter your email address.' },
              { type: 'email', message: 'Enter a valid email address.' },
            ]}
          >
            <Input autoComplete="username" autoFocus />
          </Form.Item>
          <Form.Item
            label="Password"
            name="password"
            rules={[{ required: true, message: 'Enter your password.' }]}
          >
            <Input.Password autoComplete="current-password" />
          </Form.Item>
          <Button type="primary" htmlType="submit" block loading={login.isPending}>
            Sign in
          </Button>
        </Form>
      </Card>
    </Flex>
  );
}

import { useQueryClient } from '@tanstack/react-query';
import { Alert, Button, Card, Flex, Form, Input, Typography } from 'antd';
import { useState } from 'react';
import { useLocation, useNavigate, type Location } from 'react-router';
import { getGetMeQueryKey, useLogin, useLoginTwoFactor } from '../api/endpoints/auth/auth';
import type { LoginRequest, MeResponse } from '../api/model';
import { describeError } from './errors';
import { useFormErrorHandler } from './useFormErrorHandler';

/** Problems the page shows itself: a wrong email, password or code, and too many attempts. */
const signInProblems = new Set(['INVALID_CREDENTIALS', 'TOO_MANY_REQUESTS']);

type Failure = ReturnType<typeof describeError>;

/**
 * Signing in: the email and password, then, for an account with two-factor sign-in, a code from
 * the authenticator app or a recovery code.
 */
export function SignInPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();
  const [failure, setFailure] = useState<Failure | null>(null);
  const [step, setStep] = useState<'password' | 'code'>('password');
  const from = (location.state as { from?: Location } | null)?.from;

  const signedIn = (me: MeResponse) => {
    queryClient.setQueryData(getGetMeQueryKey(), me);
    void navigate(from ? `${from.pathname}${from.search}` : '/', { replace: true });
  };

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
        {step === 'password' ? (
          <PasswordStep
            onSignedIn={signedIn}
            onCodeNeeded={() => setStep('code')}
            setFailure={setFailure}
          />
        ) : (
          <CodeStep
            onSignedIn={signedIn}
            onStartAgain={(why) => {
              setStep('password');
              setFailure(why);
            }}
            setFailure={setFailure}
          />
        )}
      </Card>
    </Flex>
  );
}

function PasswordStep({
  onSignedIn,
  onCodeNeeded,
  setFailure,
}: {
  onSignedIn: (me: MeResponse) => void;
  onCodeNeeded: () => void;
  setFailure: (failure: Failure | null) => void;
}) {
  const [form] = Form.useForm<LoginRequest>();
  const handleFormError = useFormErrorHandler(form);
  const login = useLogin({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (answer) => {
        if (answer.user) {
          onSignedIn(answer.user);
        } else if (answer.twoFactorRequired) {
          onCodeNeeded();
        }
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
  );
}

function CodeStep({
  onSignedIn,
  onStartAgain,
  setFailure,
}: {
  onSignedIn: (me: MeResponse) => void;
  onStartAgain: (why: Failure | null) => void;
  setFailure: (failure: Failure | null) => void;
}) {
  const [form] = Form.useForm<{ code: string }>();
  const [recovery, setRecovery] = useState(false);
  const handleFormError = useFormErrorHandler(form);
  const login = useLoginTwoFactor({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: onSignedIn,
      onError: (error) => {
        if (error.code === 'SIGN_IN_AGAIN') {
          onStartAgain(describeError(error));
        } else if (signInProblems.has(error.code)) {
          form.resetFields();
          setFailure(describeError(error));
        } else {
          handleFormError(error, {
            mapField: (path) => (path[0] === 'recoveryCode' ? ['code'] : path),
          });
        }
      },
    },
  });

  return (
    <Form
      form={form}
      layout="vertical"
      requiredMark={false}
      onFinish={({ code }) => {
        setFailure(null);
        login.mutate({ data: recovery ? { recoveryCode: code } : { code } });
      }}
    >
      <Typography.Paragraph>
        {recovery
          ? 'Enter one of the recovery codes you saved when you turned on two-factor sign-in. Each works once.'
          : 'Enter the six-digit code your authenticator app shows for rental-mimic.'}
      </Typography.Paragraph>
      <Form.Item
        key={recovery ? 'recovery' : 'app'}
        label={recovery ? 'Recovery code' : 'Code'}
        name="code"
        rules={[
          {
            required: true,
            whitespace: true,
            message: recovery ? 'Enter a recovery code.' : 'Enter the code from your app.',
          },
        ]}
      >
        {recovery ? (
          <Input autoComplete="off" autoFocus />
        ) : (
          <Input autoComplete="one-time-code" inputMode="numeric" maxLength={7} autoFocus />
        )}
      </Form.Item>
      <Button type="primary" htmlType="submit" block loading={login.isPending}>
        Continue
      </Button>
      <Flex justify="space-between" style={{ marginTop: 12 }}>
        <Button
          type="link"
          style={{ padding: 0 }}
          onClick={() => {
            form.resetFields();
            setRecovery(!recovery);
          }}
        >
          {recovery ? 'Use the app instead' : 'Use a recovery code'}
        </Button>
        <Button type="link" style={{ padding: 0 }} onClick={() => onStartAgain(null)}>
          Start again
        </Button>
      </Flex>
    </Form>
  );
}

import { useQueryClient } from '@tanstack/react-query';
import {
  Alert,
  App,
  Button,
  Card,
  Flex,
  Form,
  Input,
  Popconfirm,
  QRCode,
  Skeleton,
  Space,
  Typography,
} from 'antd';
import { useState } from 'react';
import {
  getGetTwoFactorQueryKey,
  useDisableTwoFactor,
  useEnableTwoFactor,
  useGetTwoFactor,
  useNewAuthenticatorKey,
  useRenewRecoveryCodes,
} from '../../api/endpoints/auth/auth';
import type { AuthenticatorKeyResponse } from '../../api/model';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';

const codeRules = [{ required: true, whitespace: true, message: 'Enter the code from your app.' }];

/**
 * The signed-in user's two-factor sign-in: turning it on with a new key (a QR code and the key as
 * text) and a code, the recovery codes, shown once, and turning it off with a code.
 */
export function TwoFactorSettings() {
  const status = useGetTwoFactor();
  const queryClient = useQueryClient();
  const [setup, setSetup] = useState<AuthenticatorKeyResponse | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);
  const refresh = () => queryClient.invalidateQueries({ queryKey: getGetTwoFactorQueryKey() });

  return (
    <Card size="small" title="Two-factor sign-in" style={{ maxWidth: 480, marginTop: 24 }}>
      {status.isPending ? (
        <Skeleton active />
      ) : codes ? (
        <RecoveryCodes codes={codes} onDone={() => setCodes(null)} />
      ) : setup ? (
        <TurnOn
          setup={setup}
          onCancel={() => setSetup(null)}
          onDone={(recoveryCodes) => {
            setSetup(null);
            setCodes(recoveryCodes);
            void refresh();
          }}
        />
      ) : status.data?.enabled ? (
        <IsOn
          recoveryCodesLeft={status.data.recoveryCodesLeft}
          onNewCodes={(recoveryCodes) => {
            setCodes(recoveryCodes);
            void refresh();
          }}
          onOff={() => void refresh()}
        />
      ) : (
        <IsOff onKey={setSetup} />
      )}
    </Card>
  );
}

function IsOff({ onKey }: { onKey: (key: AuthenticatorKeyResponse) => void }) {
  const newKey = useNewAuthenticatorKey({ mutation: { onSuccess: onKey } });
  return (
    <>
      <Typography.Paragraph>
        Off. Turn it on to sign in with a code from an authenticator app as well as your password.
      </Typography.Paragraph>
      <Button type="primary" loading={newKey.isPending} onClick={() => newKey.mutate()}>
        Turn on two-factor sign-in
      </Button>
    </>
  );
}

function TurnOn({
  setup,
  onCancel,
  onDone,
}: {
  setup: AuthenticatorKeyResponse;
  onCancel: () => void;
  onDone: (recoveryCodes: string[]) => void;
}) {
  const [form] = Form.useForm<{ code: string }>();
  const handleFormError = useFormErrorHandler(form);
  const enable = useEnableTwoFactor({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error) => handleFormError(error),
      onSuccess: (answer) => onDone(answer.recoveryCodes),
    },
  });

  return (
    <>
      <Typography.Paragraph>
        1. Scan this code with your authenticator app, or type the key into it.
      </Typography.Paragraph>
      <Flex gap="middle" align="center" wrap style={{ marginBottom: 16 }}>
        <QRCode value={setup.authenticatorUri} size={160} bordered={false} />
        <Typography.Text code copyable aria-label="Key">
          {setup.sharedKey}
        </Typography.Text>
      </Flex>
      <Typography.Paragraph>2. Enter the six-digit code the app shows.</Typography.Paragraph>
      <Form
        form={form}
        layout="vertical"
        onFinish={({ code }) => enable.mutate({ data: { code } })}
      >
        <Form.Item label="Code" name="code" rules={codeRules}>
          <Input autoComplete="one-time-code" inputMode="numeric" maxLength={7} />
        </Form.Item>
        <Space>
          <Button type="primary" htmlType="submit" loading={enable.isPending}>
            Turn on
          </Button>
          <Button onClick={onCancel}>Cancel</Button>
        </Space>
      </Form>
    </>
  );
}

function RecoveryCodes({ codes, onDone }: { codes: string[]; onDone: () => void }) {
  return (
    <>
      <Alert
        type="warning"
        showIcon
        title="Save these recovery codes now."
        description="They are shown only this once. Each signs you in once if you lose your device."
        style={{ marginBottom: 16 }}
      />
      <ol
        aria-label="Recovery codes"
        style={{
          display: 'grid',
          gridTemplateColumns: 'repeat(2, max-content)',
          gap: '4px 32px',
          margin: '0 0 16px',
        }}
      >
        {codes.map((code) => (
          <li key={code}>
            <Typography.Text code>{code}</Typography.Text>
          </li>
        ))}
      </ol>
      <Space>
        <Typography.Text copyable={{ text: codes.join('\n') }}>Copy all</Typography.Text>
        <Button type="primary" onClick={onDone}>
          I have saved them
        </Button>
      </Space>
    </>
  );
}

function IsOn({
  recoveryCodesLeft,
  onNewCodes,
  onOff,
}: {
  recoveryCodesLeft: number;
  onNewCodes: (recoveryCodes: string[]) => void;
  onOff: () => void;
}) {
  const { notification } = App.useApp();
  const [turningOff, setTurningOff] = useState(false);
  const [form] = Form.useForm<{ code: string }>();
  const handleFormError = useFormErrorHandler(form);
  const renew = useRenewRecoveryCodes({
    mutation: { onSuccess: (answer) => onNewCodes(answer.recoveryCodes) },
  });
  const disable = useDisableTwoFactor({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error) => handleFormError(error),
      onSuccess: () => {
        notification.success({ title: 'Two-factor sign-in is off.' });
        onOff();
      },
    },
  });

  return (
    <>
      <Typography.Paragraph>
        On. You have {recoveryCodesLeft} unused recovery{' '}
        {recoveryCodesLeft === 1 ? 'code' : 'codes'}.
      </Typography.Paragraph>
      {turningOff ? (
        <Form
          form={form}
          layout="vertical"
          onFinish={({ code }) => disable.mutate({ data: { code } })}
        >
          <Form.Item label="Code from your app" name="code" rules={codeRules}>
            <Input autoComplete="one-time-code" inputMode="numeric" maxLength={7} autoFocus />
          </Form.Item>
          <Space>
            <Button danger htmlType="submit" loading={disable.isPending}>
              Turn off
            </Button>
            <Button onClick={() => setTurningOff(false)}>Cancel</Button>
          </Space>
        </Form>
      ) : (
        <Space wrap>
          <Popconfirm
            title="Get new recovery codes?"
            description="The ones you have now stop working."
            okText="Get new codes"
            onConfirm={() => renew.mutate()}
          >
            <Button loading={renew.isPending}>New recovery codes</Button>
          </Popconfirm>
          <Button danger onClick={() => setTurningOff(true)}>
            Turn off two-factor sign-in
          </Button>
        </Space>
      )}
    </>
  );
}

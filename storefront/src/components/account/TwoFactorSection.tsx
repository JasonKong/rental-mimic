'use client';

import { type FormEvent, useEffect, useState } from 'react';
import {
  disableShopTwoFactor,
  enableShopTwoFactor,
  getShopTwoFactor,
  newShopAuthenticatorKey,
  renewShopRecoveryCodes,
} from '@/api/endpoints';
import type { AuthenticatorKeyResponse, TwoFactorStatus } from '@/api/model';
import { failureMessage, type FieldErrors, fieldErrorsOf, formValues } from '@/lib/account';
import { Field, FormMessage, SubmitButton } from './Field';

/** Turns two-factor sign-in on and off and gives recovery codes (M22). */
export function TwoFactorSection() {
  const [status, setStatus] = useState<TwoFactorStatus | null>(null);
  const [key, setKey] = useState<AuthenticatorKeyResponse | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [message, setMessage] = useState<string | null>(null);

  useEffect(() => {
    let current = true;
    getShopTwoFactor()
      .then((response) => {
        if (current && response.status === 200) {
          setStatus(response.data);
        }
      })
      .catch(() => undefined);
    return () => {
      current = false;
    };
  }, []);

  if (!status) {
    return null;
  }

  async function start() {
    setMessage(null);
    const response = await newShopAuthenticatorKey();
    if (response.status === 200) {
      setKey(response.data);
      setCodes(null);
    } else {
      setMessage(failureMessage(response.status));
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    const target = event.currentTarget;
    setBusy(true);
    setMessage(null);
    setErrors({});
    const data = { code: values.code ?? '' };
    if (status?.enabled) {
      const response = await disableShopTwoFactor(data);
      if (response.status === 204) {
        setStatus({ enabled: false, recoveryCodesLeft: 0 });
        setCodes(null);
        target.reset();
      } else {
        fail(response.status, response.data);
      }
    } else {
      const response = await enableShopTwoFactor(data);
      if (response.status === 200) {
        setStatus({ enabled: true, recoveryCodesLeft: response.data.recoveryCodes.length });
        setCodes(response.data.recoveryCodes);
        setKey(null);
        target.reset();
      } else {
        fail(response.status, response.data);
      }
    }

    setBusy(false);
  }

  function fail(answered: number, data: unknown) {
    setErrors(fieldErrorsOf(data));
    if (answered !== 400) {
      setMessage(failureMessage(answered));
    }
  }

  async function renew() {
    setMessage(null);
    const response = await renewShopRecoveryCodes();
    if (response.status === 200) {
      setCodes(response.data.recoveryCodes);
      setStatus({ enabled: true, recoveryCodesLeft: response.data.recoveryCodes.length });
    } else {
      setMessage(failureMessage(response.status));
    }
  }

  return (
    <div className="flex max-w-md flex-col gap-4">
      {message ? <FormMessage tone="error">{message}</FormMessage> : null}
      <p className="text-sm">
        {status.enabled
          ? `Two-factor sign-in is on. You have ${status.recoveryCodesLeft} recovery codes left.`
          : 'Two-factor sign-in is off. With it on, signing in also takes a code from an authenticator app.'}
      </p>
      {codes ? (
        <div>
          <p className="text-sm font-semibold">
            Keep these recovery codes somewhere safe. They are shown only now, and each works once.
          </p>
          <ul aria-label="Recovery codes" className="mt-2 font-mono text-sm">
            {codes.map((code) => (
              <li key={code}>{code}</li>
            ))}
          </ul>
        </div>
      ) : null}
      {!status.enabled && !key ? (
        <button type="button" onClick={start} className="self-start text-sm underline">
          Turn on two-factor sign-in
        </button>
      ) : null}
      {key && !status.enabled ? (
        <p className="text-sm">
          Add this key to your authenticator app:{' '}
          <code className="font-semibold">{key.sharedKey}</code> or{' '}
          <a href={key.authenticatorUri} className="underline">
            open it in the app
          </a>
          . Then enter the code it shows.
        </p>
      ) : null}
      {status.enabled || key ? (
        <form onSubmit={submit} noValidate className="flex flex-col gap-4">
          <Field
            name="code"
            label="Code from your authenticator app"
            autoComplete="one-time-code"
            required
            errors={errors.code}
          />
          <SubmitButton busy={busy}>{status.enabled ? 'Turn it off' : 'Turn it on'}</SubmitButton>
        </form>
      ) : null}
      {status.enabled ? (
        <button type="button" onClick={renew} className="self-start text-sm underline">
          Get new recovery codes
        </button>
      ) : null}
    </div>
  );
}

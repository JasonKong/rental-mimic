'use client';

import { useRouter } from 'next/navigation';
import { type FormEvent, useEffect, useState } from 'react';
import {
  changeShopPassword,
  closeShopAccount,
  getShopMe,
  shopLogout,
  updateShopMe,
} from '@/api/endpoints';
import type { ShopMeResponse } from '@/api/model';
import {
  failureMessage,
  type FieldErrors,
  fieldErrorsOf,
  formValues,
  signInPath,
} from '@/lib/account';
import { Field, FormMessage, SubmitButton } from './Field';
import { TwoFactorSection } from './TwoFactorSection';

interface Account {
  me: ShopMeResponse;
  /** The customer's version, for `If-Match`; none until the email is confirmed. */
  etag: string | null;
}

/**
 * The signed-in customer's account: their details, their password and closing the account. The
 * cookie only goes to /api/shop, so the page asks the API who is signed in; a signed-out visitor
 * goes to the sign-in page and comes back here.
 */
export function AccountPanel({ confirmed }: { confirmed: boolean }) {
  const router = useRouter();
  const [account, setAccount] = useState<Account | null>(null);
  const [failure, setFailure] = useState<string | null>(null);

  useEffect(() => {
    let current = true;
    getShopMe()
      .then((response) => {
        if (!current) {
          return;
        }

        // Status 0 too: the request got no answer (apiFetch).
        const status: number = response.status;
        if (response.status === 200) {
          setAccount({ me: response.data, etag: response.headers.get('ETag') });
        } else if (status === 401) {
          router.replace(signInPath('/account'));
        } else {
          setFailure(failureMessage(status));
        }
      })
      .catch(() => current && setFailure(failureMessage(0)));
    return () => {
      current = false;
    };
  }, [router]);

  async function signOut() {
    await shopLogout();
    router.replace('/');
  }

  if (failure) {
    return <FormMessage tone="error">{failure}</FormMessage>;
  }

  if (!account) {
    return <p aria-live="polite">Loading your account…</p>;
  }

  return (
    <div className="flex flex-col gap-10">
      {confirmed ? (
        <FormMessage tone="success">Your email is confirmed. Welcome to Mimic Hire.</FormMessage>
      ) : null}
      <section aria-labelledby="details-heading" className="flex flex-col gap-4">
        <h2 id="details-heading" className="text-xl font-semibold">
          Your details
        </h2>
        <p className="text-sm">
          Signed in as <strong>{account.me.email}</strong>
          {account.me.emailConfirmed ? null : ' (not confirmed yet: look for our email)'}.
        </p>
        {account.me.emailConfirmed && account.etag ? (
          <DetailsForm account={account} onSaved={setAccount} />
        ) : (
          <p className="text-sm">You can change your details once your email is confirmed.</p>
        )}
      </section>
      <section aria-labelledby="password-heading" className="flex flex-col gap-4">
        <h2 id="password-heading" className="text-xl font-semibold">
          Password
        </h2>
        <PasswordForm />
      </section>
      <section aria-labelledby="two-factor-heading" className="flex flex-col gap-4">
        <h2 id="two-factor-heading" className="text-xl font-semibold">
          Two-factor sign-in
        </h2>
        <TwoFactorSection />
      </section>
      <section aria-labelledby="close-heading" className="flex flex-col gap-4">
        <h2 id="close-heading" className="text-xl font-semibold">
          Close your account
        </h2>
        <CloseForm />
      </section>
      <button type="button" onClick={signOut} className="self-start text-sm underline">
        Sign out
      </button>
    </div>
  );
}

/** The name and phone, which are the customer's; saved with the version that was read. */
function DetailsForm({
  account,
  onSaved,
}: {
  account: Account;
  onSaved: (account: Account) => void;
}) {
  const router = useRouter();
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [message, setMessage] = useState<{ tone: 'error' | 'success'; text: string } | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    setBusy(true);
    setMessage(null);
    const response = await updateShopMe(
      { name: values.name ?? '', phone: values.phone ? values.phone : null },
      { headers: { 'If-Match': account.etag ?? '' } },
    );
    setBusy(false);
    setErrors(fieldErrorsOf(response.data));
    if (response.status === 200) {
      onSaved({ me: response.data, etag: response.headers.get('ETag') });
      setMessage({ tone: 'success', text: 'Your details are saved.' });
    } else if (response.status === 412) {
      setMessage({
        tone: 'error',
        text: 'Your details changed somewhere else while you were editing. Reload the page to see them, then try again.',
      });
    } else if (response.status === 401) {
      router.replace(signInPath('/account'));
    } else if (response.status !== 400) {
      setMessage({ tone: 'error', text: failureMessage(response.status) });
    }
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      {message ? <FormMessage tone={message.tone}>{message.text}</FormMessage> : null}
      <Field
        name="name"
        label="Name"
        autoComplete="name"
        defaultValue={account.me.name}
        required
        errors={errors.name}
      />
      <Field
        name="phone"
        label="Phone (optional)"
        type="tel"
        autoComplete="tel"
        defaultValue={account.me.phone ?? ''}
        errors={errors.phone}
      />
      <SubmitButton busy={busy}>Save my details</SubmitButton>
    </form>
  );
}

function PasswordForm() {
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [message, setMessage] = useState<{ tone: 'error' | 'success'; text: string } | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const target = event.currentTarget;
    const values = formValues(event);
    setBusy(true);
    setMessage(null);
    const response = await changeShopPassword({
      currentPassword: values.currentPassword ?? '',
      newPassword: values.newPassword ?? '',
    });
    setBusy(false);
    setErrors(fieldErrorsOf(response.data));
    if (response.status === 204) {
      target.reset();
      setMessage({
        tone: 'success',
        text: 'Your password is changed. You are signed out on your other devices.',
      });
    } else if (response.status !== 400) {
      setMessage({ tone: 'error', text: failureMessage(response.status) });
    }
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      {message ? <FormMessage tone={message.tone}>{message.text}</FormMessage> : null}
      <Field
        name="currentPassword"
        label="Current password"
        type="password"
        autoComplete="current-password"
        required
        errors={errors.currentPassword}
      />
      <Field
        name="newPassword"
        label="New password"
        type="password"
        autoComplete="new-password"
        hint="At least 10 characters, with an upper case letter, a lower case letter and a digit."
        required
        errors={errors.newPassword}
      />
      <SubmitButton busy={busy}>Change my password</SubmitButton>
    </form>
  );
}

/** Closes the account once the password is given; only a branch can open it again. */
function CloseForm() {
  const router = useRouter();
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [message, setMessage] = useState<string | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    setBusy(true);
    setMessage(null);
    const response = await closeShopAccount({ password: values.password ?? '' });
    setBusy(false);
    setErrors(fieldErrorsOf(response.data));
    if (response.status === 204) {
      router.replace('/account/closed');
    } else if (response.status !== 400) {
      setMessage(failureMessage(response.status));
    }
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      <p className="text-sm">
        Closing your account signs you out everywhere. Your hire history stays with us, and only a
        branch can open the account again.
      </p>
      {message ? <FormMessage tone="error">{message}</FormMessage> : null}
      <Field
        name="password"
        label="Your password"
        type="password"
        autoComplete="current-password"
        required
        errors={errors.password}
      />
      <SubmitButton busy={busy}>Close my account</SubmitButton>
    </form>
  );
}

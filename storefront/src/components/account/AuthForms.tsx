'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { type FormEvent, useState } from 'react';
import {
  shopConfirmEmail,
  shopForgotPassword,
  shopLogin,
  shopRegister,
  shopResendConfirmation,
  shopResetPassword,
} from '@/api/endpoints';
import {
  failureMessage,
  type FieldErrors,
  fieldErrorsOf,
  formValues,
  problemCode,
} from '@/lib/account';
import { Field, FormMessage, SubmitButton } from './Field';

/** A form's state while it talks to the API: busy, its field errors and a message for the whole form. */
function useFormState() {
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [message, setMessage] = useState<string | null>(null);
  return { busy, setBusy, errors, setErrors, message, setMessage };
}

/** Signs a customer in, then goes to `next`. Every failed sign-in gets the same message, as the API gives. */
export function SignInForm({ next }: { next: string }) {
  const router = useRouter();
  const form = useFormState();
  // Two-factor sign-in (M22): asked for once the password is right, and sent along with it.
  const [second, setSecond] = useState<'code' | 'recoveryCode' | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    form.setBusy(true);
    form.setMessage(null);
    const response = await shopLogin({
      email: values.email ?? '',
      password: values.password ?? '',
      ...(second ? { [second]: values[second] ?? '' } : {}),
    });
    form.setBusy(false);
    if (response.status === 200) {
      router.replace(next);
      return;
    }

    form.setErrors(fieldErrorsOf(response.data));
    const code = (response.data as { code?: string } | null)?.code;
    if (code === 'TWO_FACTOR_REQUIRED') {
      setSecond('code');
    } else if (code === 'INVALID_CODE') {
      form.setMessage('That code is not right.');
    } else if (response.status === 401) {
      form.setMessage('The email or password is not right.');
    } else if (response.status !== 400) {
      form.setMessage(failureMessage(response.status));
    }
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      {form.message ? <FormMessage tone="error">{form.message}</FormMessage> : null}
      <Field
        name="email"
        label="Email"
        type="email"
        autoComplete="email"
        required
        errors={form.errors.email}
      />
      <Field
        name="password"
        label="Password"
        type="password"
        autoComplete="current-password"
        required
        errors={form.errors.password}
      />
      {second ? (
        <>
          <Field
            key={second}
            name={second}
            label={second === 'code' ? 'Code from your authenticator app' : 'Recovery code'}
            autoComplete="one-time-code"
            autoFocus
            required
            errors={form.errors[second]}
          />
          <button
            type="button"
            className="self-start text-sm underline"
            onClick={() => setSecond(second === 'code' ? 'recoveryCode' : 'code')}
          >
            {second === 'code' ? 'Use a recovery code instead' : 'Use the app instead'}
          </button>
        </>
      ) : null}
      <SubmitButton busy={form.busy}>Sign in</SubmitButton>
      <p className="text-sm">
        <Link href="/account/forgot" className="underline">
          Forgot your password?
        </Link>{' '}
        ·{' '}
        <Link href="/account/register" className="underline">
          Open an account
        </Link>
      </p>
    </form>
  );
}

/** Opens an account. The answer is the same whether or not the address has one: the rest comes by email. */
export function RegisterForm() {
  const form = useFormState();
  const [sentTo, setSentTo] = useState<string | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    form.setBusy(true);
    form.setMessage(null);
    const response = await shopRegister({
      name: values.name ?? '',
      email: values.email ?? '',
      phone: values.phone ? values.phone : null,
      password: values.password ?? '',
    });
    form.setBusy(false);
    if (response.status === 202) {
      setSentTo(values.email ?? '');
      return;
    }

    form.setErrors(fieldErrorsOf(response.data));
    if (response.status !== 400) {
      form.setMessage(failureMessage(response.status));
    }
  }

  if (sentTo !== null) {
    return (
      <FormMessage tone="success">
        {`Check your email. We have sent a message to ${sentTo} with what to do next.`}
      </FormMessage>
    );
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      {form.message ? <FormMessage tone="error">{form.message}</FormMessage> : null}
      <Field name="name" label="Name" autoComplete="name" required errors={form.errors.name} />
      <Field
        name="email"
        label="Email"
        type="email"
        autoComplete="email"
        required
        errors={form.errors.email}
      />
      <Field
        name="phone"
        label="Phone (optional)"
        type="tel"
        autoComplete="tel"
        errors={form.errors.phone}
      />
      <Field
        name="password"
        label="Password"
        type="password"
        autoComplete="new-password"
        hint="At least 10 characters, with an upper case letter, a lower case letter and a digit."
        required
        errors={form.errors.password}
      />
      <SubmitButton busy={form.busy}>Open an account</SubmitButton>
      <p className="text-sm">
        Already have one?{' '}
        <Link href="/account/sign-in" className="underline">
          Sign in
        </Link>
      </p>
    </form>
  );
}

/** Asks for a reset link. The answer is the same whether or not the address has an account. */
export function ForgotForm() {
  const form = useFormState();
  const [sentTo, setSentTo] = useState<string | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    form.setBusy(true);
    form.setMessage(null);
    const response = await shopForgotPassword({ email: values.email ?? '' });
    form.setBusy(false);
    if (response.status === 202) {
      setSentTo(values.email ?? '');
      return;
    }

    form.setErrors(fieldErrorsOf(response.data));
    if (response.status !== 400) {
      form.setMessage(failureMessage(response.status));
    }
  }

  if (sentTo !== null) {
    return (
      <FormMessage tone="success">
        {`If ${sentTo} has an account, we have sent it a link to choose a new password. The link works for 1 hour.`}
      </FormMessage>
    );
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      {form.message ? <FormMessage tone="error">{form.message}</FormMessage> : null}
      <Field
        name="email"
        label="Email"
        type="email"
        autoComplete="email"
        required
        errors={form.errors.email}
      />
      <SubmitButton busy={form.busy}>Send me a link</SubmitButton>
    </form>
  );
}

/** Sends the confirmation email again, for a link that has expired. */
function ResendForm() {
  const form = useFormState();
  const [sent, setSent] = useState(false);

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    form.setBusy(true);
    form.setMessage(null);
    const response = await shopResendConfirmation({ email: values.email ?? '' });
    form.setBusy(false);
    if (response.status === 202) {
      setSent(true);
      return;
    }

    form.setErrors(fieldErrorsOf(response.data));
    if (response.status !== 400) {
      form.setMessage(failureMessage(response.status));
    }
  }

  if (sent) {
    return (
      <FormMessage tone="success">
        If that address has an account waiting to be confirmed, a new link is on its way.
      </FormMessage>
    );
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      {form.message ? <FormMessage tone="error">{form.message}</FormMessage> : null}
      <Field
        name="email"
        label="Email"
        type="email"
        autoComplete="email"
        required
        errors={form.errors.email}
      />
      <SubmitButton busy={form.busy}>Send a new link</SubmitButton>
    </form>
  );
}

/**
 * Confirms the email from the link in it. It waits for a click rather than confirming as the page
 * opens, so a mail program that opens links to check them does not use the link up.
 */
export function ConfirmEmail({ id, token }: { id?: number; token?: string }) {
  const router = useRouter();
  const [busy, setBusy] = useState(false);
  const [state, setState] = useState<'ready' | 'invalid' | 'failed'>(
    id !== undefined && token !== undefined ? 'ready' : 'invalid',
  );
  const [failure, setFailure] = useState('');

  async function confirm() {
    if (id === undefined || token === undefined) {
      return;
    }

    setBusy(true);
    const response = await shopConfirmEmail({ id, token });
    setBusy(false);
    if (response.status === 200) {
      router.replace('/account?confirmed=1');
    } else if (response.status === 400 && problemCode(response.data) === 'TOKEN_INVALID') {
      setState('invalid');
    } else {
      setFailure(failureMessage(response.status));
      setState('failed');
    }
  }

  if (state === 'invalid') {
    return (
      <div className="flex flex-col gap-4">
        <FormMessage tone="error">
          This link has expired or has already been used. If your email is not confirmed yet, ask
          for a new link.
        </FormMessage>
        <ResendForm />
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-4">
      {state === 'failed' ? <FormMessage tone="error">{failure}</FormMessage> : null}
      <p>Confirm your email address to finish opening your account.</p>
      <button
        type="button"
        onClick={confirm}
        disabled={busy}
        className="self-start rounded bg-brand-700 px-4 py-2 text-sm font-semibold text-white hover:bg-brand-600 disabled:opacity-60"
      >
        Confirm my email
      </button>
    </div>
  );
}

/** Chooses a new password from the link in a reset email. It does not sign in. */
export function ResetForm({ id, token }: { id?: number; token?: string }) {
  const form = useFormState();
  const [state, setState] = useState<'ready' | 'invalid' | 'done'>(
    id !== undefined && token !== undefined ? 'ready' : 'invalid',
  );

  async function submit(event: FormEvent<HTMLFormElement>) {
    const values = formValues(event);
    if (id === undefined || token === undefined) {
      return;
    }

    form.setBusy(true);
    form.setMessage(null);
    const response = await shopResetPassword({ id, token, password: values.password ?? '' });
    form.setBusy(false);
    if (response.status === 204) {
      setState('done');
    } else if (response.status === 400 && problemCode(response.data) === 'TOKEN_INVALID') {
      setState('invalid');
    } else {
      form.setErrors(fieldErrorsOf(response.data));
      if (response.status !== 400) {
        form.setMessage(failureMessage(response.status));
      }
    }
  }

  if (state === 'done') {
    return (
      <div className="flex flex-col gap-4">
        <FormMessage tone="success">
          Your password is changed, and you are signed out everywhere.
        </FormMessage>
        <Link href="/account/sign-in" className="self-start underline">
          Sign in with your new password
        </Link>
      </div>
    );
  }

  if (state === 'invalid') {
    return (
      <div className="flex flex-col gap-4">
        <FormMessage tone="error">This link has expired or has already been used.</FormMessage>
        <Link href="/account/forgot" className="self-start underline">
          Ask for a new link
        </Link>
      </div>
    );
  }

  return (
    <form onSubmit={submit} noValidate className="flex max-w-md flex-col gap-4">
      {form.message ? <FormMessage tone="error">{form.message}</FormMessage> : null}
      <Field
        name="password"
        label="New password"
        type="password"
        autoComplete="new-password"
        hint="At least 10 characters, with an upper case letter, a lower case letter and a digit."
        required
        errors={form.errors.password}
      />
      <SubmitButton busy={form.busy}>Set my new password</SubmitButton>
    </form>
  );
}

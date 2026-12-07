import type { FormEvent } from 'react';

/** The text of each named input of a submitted form, which is not sent the browser's way. */
export function formValues(event: FormEvent<HTMLFormElement>): Record<string, string> {
  event.preventDefault();
  const values: Record<string, string> = {};
  new FormData(event.currentTarget).forEach((value, key) => {
    values[key] = typeof value === 'string' ? value : '';
  });
  return values;
}

/** Field errors as the API sends them (M12): camelCase field names, each with its messages. */
export type FieldErrors = Record<string, string[]>;

interface Problem {
  code?: string;
  errors?: Record<string, string[] | null | undefined> | null;
}

/** The field errors of a 400 `VALIDATION_FAILED`, or none. */
export function fieldErrorsOf(data: unknown): FieldErrors {
  const errors = (data as Problem | undefined)?.errors;
  if (!errors) {
    return {};
  }

  return Object.fromEntries(
    Object.entries(errors)
      .filter((entry): entry is [string, string[]] => Array.isArray(entry[1]))
      .map(([field, messages]) => [field, messages]),
  );
}

/** A problem's stable code, such as `TOKEN_INVALID`. */
export function problemCode(data: unknown): string | undefined {
  return (data as Problem | undefined)?.code;
}

/** What to tell a visitor when a request failed for a reason no field explains. */
export function failureMessage(status: number): string {
  if (status === 429) {
    return 'Too many attempts. Wait a minute, then try again.';
  }

  if (status === 401) {
    return 'You are signed out. Sign in again to carry on.';
  }

  return 'Something went wrong on our side. Try again in a moment.';
}

/**
 * Where to go after signing in: a path on this site from the `next` parameter, or the account
 * page. Anything else, such as another site's address or `//host`, is ignored.
 */
export function safeNext(value: string | string[] | undefined): string {
  const next = Array.isArray(value) ? value[0] : value;
  if (!next || !next.startsWith('/') || next.startsWith('//') || next.startsWith('/\\')) {
    return '/account';
  }

  return next;
}

/** The sign-in page, coming back to `path` afterwards. */
export function signInPath(path: string): string {
  return `/account/sign-in?next=${encodeURIComponent(path)}`;
}

/** A positive whole number from the address bar, such as a link's login id. */
export function readId(value: string | string[] | undefined): number | undefined {
  const text = Array.isArray(value) ? value[0] : value;
  if (!text || !/^[1-9][0-9]{0,9}$/.test(text)) {
    return undefined;
  }

  const id = Number(text);
  return id <= 2_147_483_647 ? id : undefined;
}

/** One query value from the address bar, such as a link's token. */
export function readText(value: string | string[] | undefined): string | undefined {
  const text = Array.isArray(value) ? value[0] : value;
  return text ? text : undefined;
}

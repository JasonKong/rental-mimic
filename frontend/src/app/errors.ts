import type { FormInstance } from 'antd';
import { ApiError } from './http';

export type FieldNamePath = (string | number)[];

/** `days[0].closesAt` becomes `['days', 0, 'closesAt']`, the name path an antd form uses. */
export function toNamePath(field: string): FieldNamePath {
  const path: FieldNamePath = [];
  for (const part of field.split('.')) {
    const match = /^([^[\]]*)((?:\[\d+\])*)$/.exec(part);
    if (!match) {
      path.push(part);
      continue;
    }

    if (match[1]) {
      path.push(match[1]);
    }

    for (const index of (match[2] ?? '').matchAll(/\[(\d+)\]/g)) {
      path.push(Number(index[1]));
    }
  }

  return path;
}

/** What to show for an error that no form field takes. */
export function describeError(error: unknown): { title: string; detail?: string } {
  if (error instanceof ApiError) {
    return {
      title: error.problem.title ?? `The request failed with status ${error.status}.`,
      detail: error.problem.detail ?? undefined,
    };
  }

  if (error instanceof TypeError) {
    return {
      title: 'The server cannot be reached.',
      detail: 'Check the connection and try again.',
    };
  }

  return { title: 'Something went wrong.' };
}

export interface FieldErrorOptions {
  /**
   * Turns the field path the API named into the form's own, when the form does not send its
   * fields as they are: a grid of seven days that sends only the open ones, for example.
   */
  mapField?: (path: FieldNamePath) => FieldNamePath;
}

/**
 * Puts the field errors of a VALIDATION_FAILED response on the form fields they name.
 * Returns the messages for fields the form does not show, or null if the error is not a
 * validation problem at all.
 */
export function applyFieldErrors(
  form: FormInstance,
  error: unknown,
  { mapField = (path) => path }: FieldErrorOptions = {},
): string[] | null {
  if (!(error instanceof ApiError) || error.code !== 'VALIDATION_FAILED') {
    return null;
  }

  const shown = new Set(form.getFieldsError().map((field) => JSON.stringify(field.name)));
  const fields: { name: FieldNamePath; errors: string[] }[] = [];
  const leftover: string[] = [];
  for (const [key, messages] of Object.entries(error.fieldErrors)) {
    const name = mapField(toNamePath(key));
    if (shown.has(JSON.stringify(name))) {
      fields.push({ name, errors: messages });
    } else {
      leftover.push(...messages);
    }
  }

  form.setFields(fields);
  return leftover;
}

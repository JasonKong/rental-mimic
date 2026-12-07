import type { InputHTMLAttributes } from 'react';

interface FieldProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'id'> {
  /** Also the field's name in the API's field errors, such as `email`. */
  name: string;
  label: string;
  hint?: string;
  errors?: string[];
}

/**
 * A labelled input with its field errors under it, as the back office shows them. The input
 * names its hint and errors with `aria-describedby`, and is marked invalid while it has errors.
 */
export function Field({ name, label, hint, errors = [], ...input }: FieldProps) {
  const id = `field-${name}`;
  const described = [hint ? `${id}-hint` : null, errors.length > 0 ? `${id}-errors` : null]
    .filter(Boolean)
    .join(' ');
  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={id} className="text-sm font-medium">
        {label}
      </label>
      {hint ? (
        <p id={`${id}-hint`} className="text-sm text-brand-700">
          {hint}
        </p>
      ) : null}
      <input
        id={id}
        name={name}
        aria-invalid={errors.length > 0 ? true : undefined}
        aria-describedby={described || undefined}
        className="rounded border border-brand-700/40 px-3 py-2 aria-invalid:border-red-600"
        {...input}
      />
      {errors.length > 0 ? (
        <ul id={`${id}-errors`} className="text-sm text-red-700">
          {errors.map((error) => (
            <li key={error}>{error}</li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

/** A message for the whole form, read out when it appears. */
export function FormMessage({ tone, children }: { tone: 'error' | 'success'; children: string }) {
  return (
    <p
      role={tone === 'error' ? 'alert' : 'status'}
      className={
        tone === 'error'
          ? 'rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-800'
          : 'rounded border border-green-200 bg-green-50 px-3 py-2 text-sm text-green-800'
      }
    >
      {children}
    </p>
  );
}

export function SubmitButton({ busy, children }: { busy: boolean; children: string }) {
  return (
    <button
      type="submit"
      disabled={busy}
      className="self-start rounded bg-brand-700 px-4 py-2 text-sm font-semibold text-white hover:bg-brand-600 disabled:opacity-60"
    >
      {children}
    </button>
  );
}

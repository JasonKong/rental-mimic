import { Input } from 'antd';
import { useState } from 'react';
import { readDate, readLocalMinute } from './availabilityParams';

/**
 * A date, or a date and time, on the branch's wall clock, for a value kept in the URL. The
 * browser reports nothing while a part is missing, so the box keeps what is typed and passes on
 * only a whole value; when the URL changes from outside, the box shows it.
 */
export function BranchTimeInput({
  type,
  value,
  onChange,
  label,
  invalid = false,
}: {
  type: 'date' | 'datetime-local';
  value: string | undefined;
  onChange: (value: string) => void;
  label: string;
  invalid?: boolean;
}) {
  const [text, setText] = useState(value ?? '');
  const [shown, setShown] = useState(value);
  if (value !== shown) {
    setShown(value);
    setText(value ?? '');
  }

  const read = type === 'date' ? readDate : readLocalMinute;
  return (
    <Input
      type={type}
      aria-label={label}
      value={text}
      status={invalid ? 'error' : undefined}
      onChange={(event) => {
        setText(event.target.value);
        const next = read(event.target.value);
        if (next !== undefined && next !== value) {
          onChange(next);
        }
      }}
      style={{ width: type === 'date' ? 160 : 210 }}
    />
  );
}

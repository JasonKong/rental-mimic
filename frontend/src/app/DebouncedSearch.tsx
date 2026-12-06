import { Input } from 'antd';
import { useEffect, useEffectEvent, useState } from 'react';

/** How long the box waits after the last keystroke before it searches. */
export const searchDelayMs = 300;

/**
 * A search box that searches as the user types, once they pause. `value` is the search in the
 * URL: when it changes from outside (back, forward, a link), the box shows it.
 */
export function DebouncedSearch({
  value,
  onSearch,
  placeholder,
  label,
  width = 280,
}: {
  value: string;
  onSearch: (q: string) => void;
  placeholder: string;
  label: string;
  width?: number;
}) {
  const [text, setText] = useState(value);
  const [shown, setShown] = useState(value);
  if (value !== shown) {
    // The URL moved: show its search, unless it is what is already typed.
    setShown(value);
    if (value !== text.trim()) {
      setText(value);
    }
  }

  const search = useEffectEvent((q: string) => onSearch(q));
  useEffect(() => {
    if (text.trim() === value) {
      return;
    }

    const timer = setTimeout(() => search(text.trim()), searchDelayMs);
    return () => clearTimeout(timer);
  }, [text, value]);

  return (
    <Input.Search
      value={text}
      placeholder={placeholder}
      aria-label={label}
      allowClear
      onChange={(event) => setText(event.target.value)}
      onSearch={(q) => {
        if (q.trim() !== value) {
          onSearch(q.trim());
        }
      }}
      style={{ width }}
    />
  );
}

import { keepPreviousData } from '@tanstack/react-query';
import { Select } from 'antd';
import { useState } from 'react';
import { useGetUser, useListUsers } from '../../api/endpoints/users/users';

/**
 * Picks a user by searching names and emails on the server. A user chosen before (from the URL,
 * say) shows their name even when they are not among the results.
 */
export function UserPicker({
  value,
  onChange,
  label,
  placeholder = 'Search by name or email',
  width,
}: {
  value?: number;
  onChange: (value: number | undefined) => void;
  label: string;
  placeholder?: string;
  width?: number;
}) {
  const [term, setTerm] = useState('');
  const results = useListUsers(
    { ...(term.trim() !== '' && { q: term.trim() }), pageSize: 20 },
    { query: { placeholderData: keepPreviousData } },
  );
  const chosen = useGetUser(value ?? 0, { query: { enabled: value !== undefined } });

  const options = (results.data?.items ?? []).map((user) => ({
    value: user.id,
    label: `${user.displayName} (${user.email})`,
  }));
  if (value !== undefined && chosen.data && !options.some((option) => option.value === value)) {
    options.unshift({ value, label: `${chosen.data.displayName} (${chosen.data.email})` });
  }

  return (
    <Select
      aria-label={label}
      placeholder={placeholder}
      allowClear
      value={value}
      onChange={(next?: number) => onChange(next)}
      options={options}
      loading={results.isFetching}
      showSearch={{ filterOption: false, onSearch: setTerm }}
      notFoundContent={results.isFetching ? 'Searching…' : 'No users match.'}
      style={width === undefined ? undefined : { width }}
    />
  );
}

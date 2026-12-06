import { keepPreviousData } from '@tanstack/react-query';
import { Select } from 'antd';
import { useState } from 'react';
import { useGetCustomer, useListCustomers } from '../../api/endpoints/customers/customers';
import type { CustomerSummary } from '../../api/model';
import { formatPercent } from '../../app/format';

function labelOf(customer: Pick<CustomerSummary, 'code' | 'name' | 'discountPercent'>): string {
  const discount =
    customer.discountPercent > 0 ? ` (${formatPercent(customer.discountPercent)} off)` : '';
  return `${customer.code} ${customer.name}${discount}`;
}

/**
 * Picks an active customer by searching on the server. A customer chosen before (from the URL,
 * say) shows its code and name even when it is not among the search results.
 */
export function CustomerPicker({
  value,
  onChange,
  label,
  placeholder = 'Search by code, name, email or phone',
  width,
}: {
  value?: number;
  onChange: (value: number | undefined) => void;
  label: string;
  placeholder?: string;
  width?: number;
}) {
  const [term, setTerm] = useState('');
  const results = useListCustomers(
    { ...(term.trim() !== '' && { q: term.trim() }), active: true, pageSize: 20 },
    { query: { placeholderData: keepPreviousData } },
  );
  const chosen = useGetCustomer(value ?? 0, { query: { enabled: value !== undefined } });

  const options = (results.data?.items ?? []).map((customer) => ({
    value: customer.id,
    label: labelOf(customer),
  }));
  if (value !== undefined && chosen.data && !options.some((option) => option.value === value)) {
    options.unshift({ value, label: labelOf(chosen.data) });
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
      notFoundContent={results.isFetching ? 'Searching…' : 'No customers match.'}
      style={width === undefined ? undefined : { width }}
    />
  );
}

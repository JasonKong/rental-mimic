import { keepPreviousData } from '@tanstack/react-query';
import { Select } from 'antd';
import { useState } from 'react';
import { useGetProduct, useListProducts } from '../../api/endpoints/catalogue/catalogue';

/**
 * Picks a product by searching the catalogue on the server, since there are too many to list.
 * A product chosen before (from the URL, say) shows its SKU and name even when it is not among
 * the search results.
 */
export function ProductPicker({
  id,
  value,
  onChange,
  label,
  placeholder = 'Search by SKU or name',
  allowClear = false,
  width,
}: {
  id?: string;
  value?: number;
  onChange?: (value: number | undefined) => void;
  label?: string;
  placeholder?: string;
  allowClear?: boolean;
  width?: number;
}) {
  const [term, setTerm] = useState('');
  const results = useListProducts(
    { ...(term.trim() !== '' && { q: term.trim() }), pageSize: 20 },
    { query: { placeholderData: keepPreviousData } },
  );
  const chosen = useGetProduct(value ?? 0, { query: { enabled: value !== undefined } });

  const options = (results.data?.items ?? []).map((product) => ({
    value: product.id,
    label: `${product.sku} ${product.name}`,
  }));
  if (value !== undefined && chosen.data && !options.some((option) => option.value === value)) {
    options.unshift({ value, label: `${chosen.data.sku} ${chosen.data.name}` });
  }

  return (
    <Select
      id={id}
      aria-label={label}
      placeholder={placeholder}
      allowClear={allowClear}
      value={value}
      onChange={(next?: number) => onChange?.(next)}
      options={options}
      loading={results.isFetching}
      showSearch={{ filterOption: false, onSearch: setTerm }}
      notFoundContent={results.isFetching ? 'Searching…' : 'No products match.'}
      style={width === undefined ? undefined : { width }}
    />
  );
}

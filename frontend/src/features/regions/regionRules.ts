import type { QueryClient } from '@tanstack/react-query';
import type { FormRule } from 'antd';
import { requiredText } from '../../app/formRules';

const rateMessage = 'Enter a rate from 0 to 0.9999, such as 0.15 for 15 %.';

/** The region form's checks, with the API's messages. */
export const regionRules = {
  code: [
    { required: true, message: 'Use three capital letters, such as NTH.' },
    { pattern: /^[A-Z]{3}$/, message: 'Use three capital letters, such as NTH.' },
  ],
  name: requiredText('Enter a name.', 100),
  currency: [{ required: true, message: 'Choose NZD or AUD.' }],
  taxRate: [
    { required: true, message: rateMessage },
    {
      validator: (_, rate?: number | null) =>
        rate == null || (rate >= 0 && rate <= 0.9999)
          ? Promise.resolve()
          : Promise.reject(new Error(rateMessage)),
    },
    {
      // Checked on the number's own digits, so no arithmetic can round it.
      validator: (_, rate?: number | null) =>
        rate == null || /^\d+(\.\d{1,4})?$/.test(String(rate))
          ? Promise.resolve()
          : Promise.reject(new Error('Use at most four decimal places.')),
    },
  ],
} satisfies Record<string, FormRule[]>;

/**
 * After a region is created or changed. Branches show their region's name and currency, so
 * every cached branch query is stale too.
 */
export function invalidateRegions(queryClient: QueryClient): Promise<void> {
  return queryClient.invalidateQueries({
    predicate: ({ queryKey: [path] }) =>
      typeof path === 'string' && /^\/api\/(regions|branches)(\/|$)/.test(path),
  });
}

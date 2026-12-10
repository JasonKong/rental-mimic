import type { FormRule } from 'antd';
import { requiredText } from '../../app/formRules';

/** The longest turnaround the API accepts: one week, in minutes. */
export const maxTurnaroundMinutes = 10_080;

/** The longest service schedule the API accepts: two years, in days (M19). */
export const maxServiceIntervalDays = 730;

/** The longest a service may take: one week, in minutes (M19). */
export const maxServiceMinutes = 10_080;

/** The most specifications a product can have. */
export const maxSpecs = 20;

/** The product form's checks, with the API's messages. The API checks everything again. */
export const productRules = {
  sku: [
    ...requiredText('Enter a SKU.', 20),
    {
      pattern: /^[A-Z0-9]+(-[A-Z0-9]+)*$/,
      message: 'Use capital letters and digits, with single hyphens between them, such as EXC-17.',
    },
  ],
  name: requiredText('Enter a name.', 100),
  description: [{ max: 2000, message: 'Use at most 2,000 characters.' }],
  categoryId: [{ required: true, message: 'Choose a subcategory.' }],
  turnaroundMinutes: [
    {
      required: true,
      type: 'integer',
      min: 0,
      max: maxTurnaroundMinutes,
      message: 'Use 0 to 10,080 minutes (one week).',
    },
  ],
  serviceIntervalDays: [
    {
      type: 'integer',
      min: 1,
      max: maxServiceIntervalDays,
      message: 'Use 1 to 730 days, or leave it empty for no schedule.',
    },
  ],
  serviceMinutes: [
    {
      required: true,
      type: 'integer',
      min: 1,
      max: maxServiceMinutes,
      message: 'Use 1 to 10,080 minutes (one week).',
    },
  ],
  specName: requiredText('Enter a name.', 50),
  specValue: requiredText('Enter a value.', 200),
} satisfies Record<string, FormRule[]>;

/** The API's limits on a product's pictures. It checks them all again. */
export const imageLimits = {
  perProduct: 8,
  bytes: 2 * 1024 * 1024,
  altText: 200,
  types: ['image/png', 'image/jpeg', 'image/webp'],
};

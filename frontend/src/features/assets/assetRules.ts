import type { FormRule } from 'antd';
import { requiredText } from '../../app/formRules';

/** The asset forms' checks, with the API's messages. The API checks everything again. */
export const assetRules = {
  assetTag: [
    {
      required: true,
      pattern: /^[A-Z]{3}-[0-9]{4}$/,
      message: 'Use three capital letters, a hyphen and four digits, such as EXC-0042.',
    },
  ],
  productId: [{ required: true, message: 'Choose a product.' }],
  branchId: [{ required: true, message: 'Choose a branch.' }],
  serialNumber: requiredText('Enter the serial number.', 50),
  acquiredOn: [{ required: true, message: 'Enter the date it was acquired.' }],
  status: [{ required: true, message: 'Choose the new status.' }],
  reason: requiredText('Enter a reason.', 200),
} satisfies Record<string, FormRule[]>;

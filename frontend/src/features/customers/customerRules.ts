import type { FormRule } from 'antd';
import { CustomerType } from '../../api/model';
import { requiredText as text } from '../../app/formRules';

export const customerTypeLabels: Record<CustomerType, string> = {
  WalkIn: 'Walk-in',
  Account: 'Account',
};

export const customerTypeOptions = Object.values(CustomerType).map((type) => ({
  value: type,
  label: customerTypeLabels[type],
}));

/** A blank email or phone is sent as null, and the rest trimmed, as the API stores them. */
export function optionalText(value: string | null | undefined): string | null {
  const trimmed = value?.trim() ?? '';
  return trimmed === '' ? null : trimmed;
}

export const maxDiscountPercent = 50;

const discountMessage = `Use 0 to ${maxDiscountPercent} percent, to two decimal places.`;
const twoDecimals = /^[0-9]+(\.[0-9]{1,2})?$/;

/** 0 to 50 percent, in hundredths of a percent, as CustomerRules.IsDiscount in the API. */
export function isDiscount(value: unknown): boolean {
  return (
    typeof value === 'number' &&
    value >= 0 &&
    value <= maxDiscountPercent &&
    twoDecimals.test(String(value))
  );
}

/**
 * The customer form's checks, with the API's messages. The email, phone and discount depend on
 * the type, so their fields list `type` as a dependency. The API checks everything again.
 */
export const customerRules = {
  name: text('Enter a name.', 100),
  type: [{ required: true, message: 'Choose walk-in or account.' }],
  email: [
    ({ getFieldValue }) => ({
      required: getFieldValue('type') === CustomerType.Account,
      whitespace: true,
      message: 'Account customers need an email.',
    }),
    {
      type: 'email',
      transform: (value?: string) => value?.trim(),
      message: 'Enter an email address such as name@example.com.',
    },
    {
      max: 254,
      transform: (value?: string) => value?.trim(),
      message: 'Use at most 254 characters.',
    },
  ],
  phone: [
    ({ getFieldValue }) => ({
      required: getFieldValue('type') === CustomerType.WalkIn,
      whitespace: true,
      message: 'Walk-in customers need a phone number.',
    }),
    { pattern: /^[0-9 +()-]*$/, message: 'Use digits, spaces and + ( ) - only.' },
    {
      max: 30,
      transform: (value?: string) => value?.trim(),
      message: 'Use at most 30 characters.',
    },
  ],
  discountPercent: [
    {
      validator: (_, value: unknown) =>
        isDiscount(value) ? Promise.resolve() : Promise.reject(new Error(discountMessage)),
    },
    ({ getFieldValue }) => ({
      validator: (_, value: unknown) =>
        getFieldValue('type') === CustomerType.WalkIn && isDiscount(value) && value !== 0
          ? Promise.reject(new Error('Walk-in customers have no discount.'))
          : Promise.resolve(),
    }),
  ],
} satisfies Record<string, FormRule[]>;

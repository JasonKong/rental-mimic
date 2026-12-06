import type { FormRule } from 'antd';
import { requiredText as text } from '../../app/formRules';

/**
 * The branch form's checks, with the API's messages, so most mistakes are caught before the
 * request. The API checks everything again; its field errors land on the same fields.
 */
export const branchRules = {
  code: [
    { required: true, message: 'Use three capital letters and two digits, such as AKL01.' },
    {
      pattern: /^[A-Z]{3}[0-9]{2}$/,
      message: 'Use three capital letters and two digits, such as AKL01.',
    },
  ],
  name: text('Enter a name.', 100),
  regionId: [{ required: true, message: 'Choose a region.' }],
  timeZoneId: [{ required: true, message: 'Choose a time zone such as Pacific/Auckland.' }],
  addressLine: text('Enter the street address.', 200),
  city: text('Enter the city.', 100),
  postcode: text('Enter the postcode.', 10),
  phone: [
    ...text('Enter a phone number.', 30),
    { pattern: /^[0-9 +()-]*$/, message: 'Use digits, spaces and + ( ) - only.' },
  ],
} satisfies Record<string, FormRule[]>;

/** Every IANA time zone the browser knows, plus `current` if it does not know that one. */
export function timeZoneOptions(current?: string): { value: string; label: string }[] {
  const zones = Intl.supportedValuesOf('timeZone');
  const all = current && !zones.includes(current) ? [current, ...zones] : zones;
  return all.map((zone) => ({ value: zone, label: zone }));
}

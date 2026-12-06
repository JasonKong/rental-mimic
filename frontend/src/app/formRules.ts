import type { FormRule } from 'antd';

/** A required text field of at most `max` characters, with the API's messages. */
export function requiredText(message: string, max: number): FormRule[] {
  return [
    { required: true, whitespace: true, message },
    { max, message: `Use at most ${max} characters.` },
  ];
}

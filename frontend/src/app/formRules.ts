import type { FormRule } from 'antd';

/** The storefront's names in URLs (M11), as the API checks them. */
export const slugPattern = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;

/** An optional slug field: left empty, the API makes one from the name (or keeps the one there is). */
export const slugRules: FormRule[] = [
  { max: 60, message: 'Use at most 60 characters.' },
  {
    pattern: slugPattern,
    message:
      'Use lower-case letters and digits with single hyphens between them, such as mini-excavators.',
  },
];

/** What a slug field sends: its text, or null when it is empty so the API decides. */
export function slugOrNull(value: string | null | undefined): string | null {
  const slug = value?.trim();
  return slug ? slug : null;
}

/** A required text field of at most `max` characters, with the API's messages. */
export function requiredText(message: string, max: number): FormRule[] {
  return [
    { required: true, whitespace: true, message },
    { max, message: `Use at most ${max} characters.` },
  ];
}

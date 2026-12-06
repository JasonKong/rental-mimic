import type { FormRule } from 'antd';
import { requiredText } from '../../app/formRules';

/** The category form's check, with the API's messages. */
export const categoryRules = {
  name: requiredText('Enter a name.', 50),
} satisfies Record<string, FormRule[]>;

import { App, type FormInstance } from 'antd';
import { useCallback } from 'react';
import { isSessionEnded, reportError } from './errorBus';
import { applyFieldErrors, type FieldErrorOptions } from './errors';

/**
 * For a form's mutation (mark it `meta: { handlesErrors: true }`): field errors go on the
 * fields, any left over become one notification, and anything else goes to the app's handler.
 */
export function useFormErrorHandler(
  form: FormInstance,
): (error: unknown, options?: FieldErrorOptions) => void {
  const { notification } = App.useApp();
  return useCallback(
    (error: unknown, options?: FieldErrorOptions) => {
      if (isSessionEnded(error)) {
        reportError(error);
        return;
      }

      const leftover = applyFieldErrors(form, error, options);
      if (leftover === null) {
        reportError(error);
      } else if (leftover.length > 0) {
        notification.error({
          title: 'Some values were not accepted.',
          description: leftover.join(' '),
        });
      }
    },
    [form, notification],
  );
}

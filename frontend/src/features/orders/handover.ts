import { useQueryClient } from '@tanstack/react-query';
import { App, type FormInstance } from 'antd';
import { useState } from 'react';
import { getGetOrderQueryKey, getListOrderEventsQueryKey } from '../../api/endpoints/orders/orders';
import type { OrderLineResponse, OrderResponse, OrderUnit } from '../../api/model';
import { isSessionEnded, reportError } from '../../app/errorBus';
import { applyFieldErrors, describeError, type FieldErrorOptions } from '../../app/errors';
import { ApiError } from '../../app/http';

/** The longest note the API keeps for a returned unit. */
export const maxNoteLength = 200;

/** An asset tag as the API takes it: three capital letters, a hyphen and four digits. */
export const assetTagPattern = /^[A-Z]{3}-\d{4}$/;

/** A tag as typed or scanned, read as the API reads it: in capitals, without surrounding spaces. */
export function normalizeTag(tag: string | undefined): string {
  return (tag ?? '').trim().toUpperCase();
}

/** A unit of the order with its line, in the order the API lists them and the dialogs send them. */
export interface LineUnit {
  line: OrderLineResponse;
  unit: OrderUnit;
}

export function unitsOf(order: OrderResponse): LineUnit[] {
  return order.lines.flatMap((line) => line.assets.map((unit) => ({ line, unit })));
}

export interface HandoverProblem {
  title: string;
  detail?: string;
}

/**
 * What a check-out or check-in dialog does with an error. Field errors go on the units they name
 * and the rest show in the dialog; a stale version reloads the order and closes the dialog,
 * since the units may have changed; any other refusal shows in the dialog, and the order is
 * loaded again for its current actions. `options.mapField` turns the API's field names into the
 * form's, when the form lists units the request leaves out.
 */
export function useHandoverErrors(
  form: FormInstance,
  order: OrderResponse,
  onClose: () => void,
  options: FieldErrorOptions = {},
) {
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const [problem, setProblem] = useState<HandoverProblem | null>(null);

  const reload = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: getGetOrderQueryKey(order.id) }),
      queryClient.invalidateQueries({ queryKey: getListOrderEventsQueryKey(order.id) }),
    ]);

  const handle = (error: unknown) => {
    if (isSessionEnded(error)) {
      reportError(error);
      return;
    }

    if (error instanceof ApiError && error.code === 'STALE_VERSION') {
      notification.warning({
        title: 'Someone else changed this order.',
        description: 'The page now shows their version. Check it and try again.',
      });
      void reload();
      onClose();
      return;
    }

    const leftover = applyFieldErrors(form, error, options);
    if (leftover !== null) {
      setProblem(
        leftover.length > 0
          ? { title: 'Some units were not accepted.', detail: leftover.join(' ') }
          : null,
      );
      return;
    }

    if (error instanceof ApiError) {
      void reload();
    }

    setProblem(describeError(error));
  };

  return { problem, clearProblem: () => setProblem(null), handle };
}

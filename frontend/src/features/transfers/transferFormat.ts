import type { TransferBlocker, TransferStatus } from '../../api/model';
import { bookingKindLabels } from '../availability/availabilityFormat';
import { formatOrderTime } from '../orders/orderFormat';

export const transferStatusLabels: Record<TransferStatus, string> = {
  Requested: 'Requested',
  InTransit: 'In transit',
  Received: 'Received',
  Cancelled: 'Cancelled',
};

export const transferStatusColors: Record<TransferStatus, string> = {
  Requested: 'blue',
  InTransit: 'purple',
  Received: 'green',
  Cancelled: 'default',
};

export const transferStatusOptions = (Object.keys(transferStatusLabels) as TransferStatus[]).map(
  (status) => ({ value: status, label: transferStatusLabels[status] }),
);

/** The longest note or cancellation reason the API keeps. */
export const maxTransferNoteLength = 200;

/** The most units one transfer takes. */
export const maxTransferUnits = 20;

/**
 * Why a unit cannot go at the dispatch: "Order from Tue 2 Mar 2027, 8:00 am to Thu 4 Mar 2027,
 * 6:00 pm", or "Transfer from …, until received" for a unit already on another transfer.
 */
export function describeBlocker(blocker: TransferBlocker): string {
  const what = `${bookingKindLabels[blocker.kind]} from ${formatOrderTime(blocker.startAt)}`;
  return blocker.blockedUntil === null
    ? `${what}, until received`
    : `${what} to ${formatOrderTime(blocker.blockedUntil)}`;
}

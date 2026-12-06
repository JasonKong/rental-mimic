import type { BoardConflictKind } from '../../api/model';

/** How often the board is read again while it is open. */
export const boardRefreshMs = 60_000;

export const conflictLabels: Record<BoardConflictKind, { title: string; detail: string }> = {
  Overdue: {
    title: 'Overdue and booked again',
    detail: 'Still out on an overdue order, and booked again within 24 hours.',
  },
  LateReturn: {
    title: 'Returned late',
    detail: 'Came back late and is still in turnaround over its next booking.',
  },
  OutOfService: {
    title: 'Out of service',
    detail: 'Reserved for an order but under repair or retired: swap it at check-out.',
  },
};

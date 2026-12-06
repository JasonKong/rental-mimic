import type {
  CreateOrderRequest,
  OrderResponse,
  QuoteRequest,
  UpdateOrderRequest,
} from '../../api/model';
import type { QuoteLineInput } from '../quotes/quoteParams';

/** The longest note the API keeps on an order. */
export const maxNotesLength = 500;

/**
 * The steps of the order form. The dates come before the products, since what is free and what
 * it costs depend on the period.
 */
export const orderSteps = ['Customer', 'Dates', 'Products', 'Review'] as const;

/** An order being written: branch-local times in whole minutes, as the API takes them. */
export interface OrderDraft {
  branchId?: number;
  customerId?: number;
  pickupAt?: string;
  returnAt?: string;
  lines: QuoteLineInput[];
  notes: string;
}

/** 2027-03-02T08:00 for 2027-03-02T08:00:00+13:00: the wall clock of a time the API sent at the branch's offset. */
export function localMinuteOf(instant: string): string {
  return instant.slice(0, 16);
}

/** An order as the form starts editing it. */
export function draftOf(order: OrderResponse): OrderDraft {
  return {
    branchId: order.branch.id,
    customerId: order.customer.id,
    pickupAt: localMinuteOf(order.pickupAt),
    returnAt: localMinuteOf(order.returnAt),
    lines: order.lines.map((line) => ({ productId: line.productId, quantity: line.quantity })),
    notes: order.notes ?? '',
  };
}

/** What still keeps the draft on a step, or null when it can go on to the next. */
export function stepProblem(draft: OrderDraft, step: number): string | null {
  switch (step) {
    case 0:
      if (draft.branchId === undefined) {
        return 'Choose a branch.';
      }

      return draft.customerId === undefined ? 'Choose a customer.' : null;
    case 1:
      if (draft.pickupAt === undefined || draft.returnAt === undefined) {
        return 'Choose the pickup and the return.';
      }

      return draft.returnAt <= draft.pickupAt ? 'Return after the pickup.' : null;
    case 2:
      return draft.lines.length === 0 ? 'Add a product.' : null;
    default:
      return null;
  }
}

/** The live price of the draft, once it has a branch, a period and a product. */
export function toQuoteRequest(draft: OrderDraft): QuoteRequest | undefined {
  const { branchId, pickupAt, returnAt, customerId, lines } = draft;
  if (
    branchId === undefined ||
    pickupAt === undefined ||
    returnAt === undefined ||
    returnAt <= pickupAt ||
    lines.length === 0
  ) {
    return undefined;
  }

  return { branchId, pickupAt, returnAt, lines, ...(customerId !== undefined && { customerId }) };
}

function notesOf(draft: OrderDraft): string | null {
  const notes = draft.notes.trim();
  return notes === '' ? null : notes;
}

/** The request for POST /api/orders, from a draft that has passed every step. */
export function toCreateRequest(draft: OrderDraft): CreateOrderRequest {
  return {
    branchId: draft.branchId ?? 0,
    ...toUpdateRequest(draft),
  };
}

/** The request for PUT /api/orders/{id}, from a draft that has passed every step: the branch stays. */
export function toUpdateRequest(draft: OrderDraft): UpdateOrderRequest {
  return {
    customerId: draft.customerId ?? 0,
    pickupAt: draft.pickupAt ?? '',
    returnAt: draft.returnAt ?? '',
    lines: draft.lines,
    notes: notesOf(draft),
  };
}

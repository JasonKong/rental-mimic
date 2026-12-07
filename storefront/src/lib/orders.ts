import type { OrderStatus } from '@/api/model';

/** An order's status as a customer reads it (M13). Quotes are the staff's drafts and never shown. */
export function statusText(status: OrderStatus): string {
  switch (status) {
    case 'Reserved':
      return 'Reserved';
    case 'OnRent':
      return 'On hire';
    case 'Returned':
      return 'Returned';
    case 'Closed':
      return 'Completed';
    case 'Cancelled':
      return 'Cancelled';
    default:
      return 'Being prepared';
  }
}

/** An order number as the API makes them, such as `AKL01-000042`; nothing else names an order. */
export function isOrderNumber(text: string): boolean {
  return text.length <= 30 && /^[A-Z0-9]+-[0-9]+$/.test(text);
}

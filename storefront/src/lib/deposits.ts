import type { PaymentStatus } from '@/api/model';

/** A deposit's status as a customer reads it (M14). A refund that keeps failing is staff's to sort out. */
export function depositStatusText(status: PaymentStatus): string {
  switch (status) {
    case 'Pending':
      return 'Waiting to be paid';
    case 'Paid':
      return 'Paid';
    case 'Expired':
      return 'Not paid in time';
    case 'Refunded':
      return 'Refunded';
    default:
      return 'Being refunded';
  }
}

/** Only an http or https address is a page to send the customer to; anything else is ignored. */
export function isPageUrl(url: string | null | undefined): url is string {
  if (!url) {
    return false;
  }

  try {
    const { protocol } = new URL(url);
    return protocol === 'https:' || protocol === 'http:';
  } catch {
    return false;
  }
}

/** Leaves the storefront for the payment provider's page, or comes back from it. */
export function leaveFor(url: string): void {
  window.location.assign(url);
}

/** A checkout session's ID as providers make them, such as `cs_test_…` or the fake's `cs_fake_…`. */
export function isSessionId(text: string): boolean {
  return /^cs_[A-Za-z0-9_]{1,200}$/.test(text);
}

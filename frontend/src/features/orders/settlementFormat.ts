import type { ChargeType, PaymentKind, PaymentMethod, SettlementResponse } from '../../api/model';

export const chargeTypeLabels: Record<ChargeType, string> = {
  Damage: 'Damage',
  Cleaning: 'Cleaning',
  Other: 'Other',
};

export const paymentMethodLabels: Record<PaymentMethod, string> = {
  Cash: 'Cash',
  Card: 'Card',
  BankTransfer: 'Bank transfer',
  Online: 'Card (online deposit)',
};

export const paymentKindLabels: Record<PaymentKind, string> = {
  Payment: 'Payment',
  Refund: 'Refund',
};

/** The longest description of a charge, and reference of a payment, the API keeps. */
export const maxChargeDescriptionLength = 200;
export const maxReferenceLength = 100;
export const maxWriteOffReasonLength = 200;

/** The most a charge can be, before tax. */
export const maxChargeAmount = 100_000;

export type BalanceSide = 'owed' | 'refundable' | 'settled';

/**
 * Whose the balance is. The API calculates it; this only reads its sign: a positive balance is
 * what the customer owes, a negative one is what the branch owes the customer.
 */
export function balanceSide(settlement: Pick<SettlementResponse, 'balance'>): BalanceSide {
  const amount = Number(settlement.balance.amount);
  if (amount > 0) {
    return 'owed';
  }

  return amount < 0 ? 'refundable' : 'settled';
}

/** The balance without its sign, as the API sent it. */
export function unsignedAmount(amount: string): string {
  return amount.startsWith('-') ? amount.slice(1) : amount;
}

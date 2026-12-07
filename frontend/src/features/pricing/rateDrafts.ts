import type { PriceListRow, PriceRateInput, ProductRates } from '../../api/model';

export const rateFields = [
  'halfDayRate',
  'dayRate',
  'weekRate',
  'monthRate',
  'weekendRate',
  'longTermRate',
  'minimumCharge',
] as const;

export type RateField = (typeof rateFields)[number];

/** Rates a product may be priced without. */
const optionalFields: readonly RateField[] = ['halfDayRate', 'weekendRate', 'longTermRate'];

export const rateLabels: Record<RateField, string> = {
  halfDayRate: 'Half day',
  dayRate: 'Day',
  weekRate: 'Week',
  monthRate: 'Month',
  weekendRate: 'Weekend',
  longTermRate: 'Long-term',
  minimumCharge: 'Minimum',
};

/** A product's rates as typed in the editor: amount text, empty for none. */
export type RateDraft = Record<RateField, string>;

/** Errors on one product's cells. */
export type RateErrors = Partial<Record<RateField, string>>;

export const amountExample = 'Enter an amount in whole cents, such as 180.00.';

const amountPattern = /^([0-9]{1,7})(?:\.([0-9]{1,2}))?$/;
const blankDraft: RateDraft = {
  halfDayRate: '',
  dayRate: '',
  weekRate: '',
  monthRate: '',
  weekendRate: '',
  longTermRate: '',
  minimumCharge: '',
};

/** The editor's starting text for a product's rates; a product the list does not price is blank. */
export function draftOf(rates: ProductRates | PriceRateInput | null): RateDraft {
  if (rates === null) {
    return blankDraft;
  }

  return {
    halfDayRate: rates.halfDayRate ?? '',
    dayRate: rates.dayRate,
    weekRate: rates.weekRate,
    monthRate: rates.monthRate,
    weekendRate: rates.weekendRate ?? '',
    longTermRate: rates.longTermRate ?? '',
    minimumCharge: rates.minimumCharge,
  };
}

/**
 * An amount as the API writes it, such as "180.00" for "180" or "0180.5": the same text for the
 * same amount, so typing a rate as it was does not count as a change. Only the text is
 * rearranged; no arithmetic is done. Text that is not an amount is returned trimmed.
 */
export function canonicalAmount(text: string): string {
  const trimmed = text.trim();
  const match = amountPattern.exec(trimmed);
  if (!match) {
    return trimmed;
  }

  const whole = (match[1] ?? '0').replace(/^0+(?=[0-9])/, '');
  const cents = (match[2] ?? '').padEnd(2, '0');
  return `${whole}.${cents}`;
}

export function isBlank(draft: RateDraft): boolean {
  return rateFields.every((field) => draft[field].trim() === '');
}

export function isChanged(draft: RateDraft, original: RateDraft, field: RateField): boolean {
  return canonicalAmount(draft[field]) !== canonicalAmount(original[field]);
}

/** How many cells differ from the saved rates. */
export function countChanges(
  drafts: Record<number, RateDraft>,
  originals: Record<number, RateDraft>,
): number {
  return Object.entries(drafts).reduce(
    (count, [productId, draft]) =>
      count +
      rateFields.filter((field) =>
        isChanged(draft, originals[Number(productId)] ?? blankDraft, field),
      ).length,
    0,
  );
}

/**
 * The checks the editor can make on its own, with the API's messages: a product is priced with
 * a day, week and month rate and a minimum charge, or not at all, and every amount is in whole
 * cents. Comparing amounts, such as a half day or a weekend against a day, is left to the API.
 */
export function checkDraft(draft: RateDraft): RateErrors {
  if (isBlank(draft)) {
    return {};
  }

  const errors: RateErrors = {};
  for (const field of rateFields) {
    const text = draft[field].trim();
    if (text === '') {
      if (!optionalFields.includes(field)) {
        errors[field] = 'Enter an amount.';
      }
    } else if (!amountPattern.test(text)) {
      errors[field] = amountExample;
    } else if (field !== 'minimumCharge' && canonicalAmount(text) === '0.00') {
      errors[field] = optionalFields.includes(field)
        ? 'Use an amount above 0, or leave it empty.'
        : 'Use an amount above 0.';
    }
  }

  return errors;
}

/** A product's rates as the API takes them. */
export function toRateInput(productId: number, draft: RateDraft): PriceRateInput {
  const optional = (text: string) => (text.trim() === '' ? null : canonicalAmount(text));
  return {
    productId,
    halfDayRate: optional(draft.halfDayRate),
    dayRate: canonicalAmount(draft.dayRate),
    weekRate: canonicalAmount(draft.weekRate),
    monthRate: canonicalAmount(draft.monthRate),
    weekendRate: optional(draft.weekendRate),
    longTermRate: optional(draft.longTermRate),
    minimumCharge: canonicalAmount(draft.minimumCharge),
  };
}

/** Every product's starting text, by product ID. */
export function draftsOf(rows: PriceListRow[]): Record<number, RateDraft> {
  return Object.fromEntries(rows.map((row) => [row.productId, draftOf(row.rates)]));
}

/**
 * Field errors the API keyed by the position of a rate in the request, such as
 * `rates[3].dayRate`, put on the cells of the product that was sent there. Errors on no cell,
 * such as `percent`, are returned in `other`, with their keys.
 */
export function rateErrorsFrom(
  fieldErrors: Record<string, string[]>,
  sentProductIds: number[],
): { cells: Record<number, RateErrors>; other: Record<string, string[]> } {
  const cells: Record<number, RateErrors> = {};
  const other: Record<string, string[]> = {};
  for (const [key, messages] of Object.entries(fieldErrors)) {
    const match = /^rates\[(\d+)\]\.(\w+)$/.exec(key);
    const productId = match ? sentProductIds[Number(match[1])] : undefined;
    const field = rateFields.find((name) => name === match?.[2]);
    if (productId !== undefined && field !== undefined) {
      cells[productId] = { ...cells[productId], [field]: messages.join(' ') };
    } else {
      other[key] = messages;
    }
  }

  return { cells, other };
}

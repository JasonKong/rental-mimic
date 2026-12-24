import type { PublicProductRates } from '@/api/model';
import { formatMoney } from './format';

/** The "from" prices a read answered, by product slug. A product with no rate has no entry. */
export type RatesBySlug = ReadonlyMap<string, PublicProductRates['rates']>;

export function ratesBySlug(answer: readonly PublicProductRates[]): RatesBySlug {
  return new Map(answer.filter((p) => p.rates.length > 0).map((p) => [p.product, p.rates]));
}

/** One product's prices as a visitor sees them; <c>own</c> marks the ones of the customer's own list. */
export type ShownRate = PublicProductRates['rates'][number] & { own?: boolean };

/** The public prices with a signed-in customer's own in place of them, currency by currency. */
export function withOwnRates(
  shared: RatesBySlug | null,
  own: RatesBySlug | null,
): ReadonlyMap<string, ShownRate[]> | null {
  if (!shared) {
    return null;
  }

  return new Map(
    [...shared].map(([slug, rates]) => {
      const mine = own?.get(slug) ?? [];
      const currencies = new Set(mine.map((rate) => rate.dayRate.currency));
      return [
        slug,
        [
          ...rates.filter((rate) => !currencies.has(rate.dayRate.currency)),
          ...mine.map((rate) => ({ ...rate, own: true })),
        ],
      ];
    }),
  );
}

/**
 * One line for each currency a product is priced in, such as "From $180.00 a day". A day rate is
 * before tax, and two currencies are never compared, so each has its own line.
 */
export function fromPriceLines(rates: readonly ShownRate[]): string[] {
  return [...rates]
    .sort((a, b) => a.dayRate.currency.localeCompare(b.dayRate.currency))
    .map((rate) => `From ${formatMoney(rate.dayRate)} a day${rate.own ? ', your price' : ''}`);
}

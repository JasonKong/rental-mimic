import type { PublicProductRates } from '@/api/model';
import { formatMoney } from './format';

/** The "from" prices a read answered, by product slug. A product with no rate has no entry. */
export type RatesBySlug = ReadonlyMap<string, PublicProductRates['rates']>;

export function ratesBySlug(answer: readonly PublicProductRates[]): RatesBySlug {
  return new Map(answer.filter((p) => p.rates.length > 0).map((p) => [p.product, p.rates]));
}

/**
 * One line for each currency a product is priced in, such as "From $180.00 a day". A day rate is
 * before tax, and two currencies are never compared, so each has its own line.
 */
export function fromPriceLines(rates: PublicProductRates['rates']): string[] {
  return [...rates]
    .sort((a, b) => a.dayRate.currency.localeCompare(b.dayRate.currency))
    .map((rate) => `From ${formatMoney(rate.dayRate)} a day`);
}

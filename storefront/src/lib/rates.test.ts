import { describe, expect, it } from 'vitest';
import type { Currency, PublicProductRates } from '@/api/model';
import { fromPriceLines, ratesBySlug } from './rates';

const branch = { slug: 'auckland', name: 'Auckland' };
const product = (slug: string, ...rates: [string, Currency][]): PublicProductRates => ({
  product: slug,
  rates: rates.map(([amount, currency]) => ({ dayRate: { amount, currency }, branch })),
});

describe('fromPriceLines', () => {
  it('has a line for each currency, in the currencies order, and never mixes them', () => {
    const lines = fromPriceLines(product('x', ['170.00', 'AUD'], ['180.00', 'NZD']).rates);

    expect(lines).toEqual(['From A$170.00 a day', 'From $180.00 a day']);
  });
});

describe('ratesBySlug', () => {
  it('leaves out a product with no rate', () => {
    const map = ratesBySlug([product('a', ['10.00', 'NZD']), product('b')]);

    expect([...map.keys()]).toEqual(['a']);
  });
});

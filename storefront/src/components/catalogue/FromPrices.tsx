'use client';

import { createContext, type ReactNode, useContext, useEffect, useState } from 'react';
import { getPublicRates } from '@/api/endpoints';
import { fromPriceLines, ratesBySlug, type RatesBySlug } from '@/lib/rates';

const FromPricesContext = createContext<RatesBySlug | null>(null);

/**
 * Reads the "from" prices of a page's products once, from the browser (M18), so the page itself,
 * which is cached, stays the same for every visitor. A read that fails shows nothing.
 */
export function FromPricesProvider({ slugs, children }: { slugs: string[]; children: ReactNode }) {
  const [rates, setRates] = useState<RatesBySlug | null>(null);
  const key = slugs.join(',');

  useEffect(() => {
    if (key === '') {
      return;
    }

    let current = true;
    getPublicRates({ product: key.split(',') })
      .then((response) => {
        if (current && response.status === 200) {
          setRates(ratesBySlug(response.data));
        }
      })
      .catch(() => undefined);
    return () => {
      current = false;
    };
  }, [key]);

  return <FromPricesContext.Provider value={rates}>{children}</FromPricesContext.Provider>;
}

/** "From $180.00 a day" for a product, before tax; nothing until it is known or when it has no rate. */
export function FromPrice({ slug }: { slug: string }) {
  const rates = useContext(FromPricesContext)?.get(slug);
  if (!rates) {
    return null;
  }

  return (
    <p className="mt-2 text-sm font-semibold">
      {fromPriceLines(rates).map((line) => (
        <span key={line} className="block">
          {line}
        </span>
      ))}
      <span className="block text-xs font-normal text-brand-700">Before tax</span>
    </p>
  );
}

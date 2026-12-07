'use client';

import Link from 'next/link';
import { usePathname } from 'next/navigation';
import { useEffect, useState } from 'react';
import { getShopMe } from '@/api/endpoints';

/**
 * "Sign in", or the signed-in customer's cart (M13) and name, in the header. It asks the API from
 * the browser after the page has loaded, and again on each page, so the pages themselves, which
 * are cached, stay the same for every visitor.
 */
export function AccountLink() {
  const pathname = usePathname();
  const [name, setName] = useState<string | null>(null);

  useEffect(() => {
    let current = true;
    getShopMe()
      .then((response) => {
        if (current) {
          setName(response.status === 200 ? response.data.name : null);
        }
      })
      .catch(() => current && setName(null));
    return () => {
      current = false;
    };
  }, [pathname]);

  return name === null ? (
    <Link href="/account/sign-in" className="text-brand-900 hover:text-brand-600">
      Sign in
    </Link>
  ) : (
    <span className="flex gap-6">
      <Link href="/cart" className="text-brand-900 hover:text-brand-600">
        Cart
      </Link>
      <Link
        href="/account"
        aria-label={`Your account: ${name}`}
        className="text-brand-900 hover:text-brand-600"
      >
        {name}
      </Link>
    </span>
  );
}

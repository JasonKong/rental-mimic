import type { Metadata } from 'next';
import type { ReactNode } from 'react';

/**
 * The account pages (M12) are each visitor's own: kept out of search engines, and rendered for
 * each request. Their forms are client components that call /api/shop through the proxy.
 */
export const metadata: Metadata = { robots: { index: false, follow: false } };

export const dynamic = 'force-dynamic';

export default function AccountLayout({ children }: { children: ReactNode }) {
  return <div className="max-w-3xl">{children}</div>;
}

import type { Metadata } from 'next';
import type { ReactNode } from 'react';
import { SiteFooter } from '@/components/SiteFooter';
import { SiteHeader } from '@/components/SiteHeader';
import { defaultDescription, defaultTitle, indexingAllowed, siteName, siteUrl } from '@/lib/site';
import './globals.css';

/** The site's name and address for every page; `metadataBase` makes each page's paths absolute. */
export async function generateMetadata(): Promise<Metadata> {
  return {
    metadataBase: await siteUrl(),
    title: { default: defaultTitle, template: `%s · ${siteName}` },
    description: defaultDescription,
    openGraph: { type: 'website', siteName, locale: 'en_NZ' },
    // With NO_INDEX=true no page may be listed, whatever it says itself.
    ...(indexingAllowed() ? {} : { robots: { index: false, follow: false } }),
  };
}

export default function RootLayout({ children }: { children: ReactNode }) {
  return (
    <html lang="en-NZ">
      <body className="flex min-h-screen flex-col bg-white font-sans text-brand-900 antialiased">
        <SiteHeader />
        <main id="main" className="mx-auto w-full max-w-6xl flex-1 px-4 py-8">
          {children}
        </main>
        <SiteFooter />
      </body>
    </html>
  );
}

import Link from 'next/link';
import { maxSearchLength } from '@/lib/catalogue';
import { AccountLink } from './account/AccountLink';

const links = [
  { href: '/equipment', label: 'Equipment' },
  { href: '/branches', label: 'Branches' },
];

/** The brand, the main navigation with the account link (M12), and a link that skips past them for keyboard users. */
export function SiteHeader() {
  return (
    <header className="border-b border-brand-100 bg-white">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:left-4 focus:top-4 focus:z-10 focus:rounded focus:bg-white focus:px-3 focus:py-2"
      >
        Skip to content
      </a>
      <div className="mx-auto flex max-w-6xl items-center justify-between gap-6 px-4 py-4">
        <Link href="/" className="text-xl font-bold tracking-tight text-brand-700">
          Mimic Hire
        </Link>
        <form method="get" action="/search" role="search" className="flex flex-1 justify-center">
          <label htmlFor="site-search" className="sr-only">
            Search the equipment
          </label>
          <input
            id="site-search"
            type="search"
            name="q"
            placeholder="Search the equipment"
            maxLength={maxSearchLength}
            className="w-full max-w-xs rounded-l border border-brand-600 px-3 py-1.5 text-sm"
          />
          <button
            type="submit"
            className="rounded-r bg-brand-600 px-3 py-1.5 text-sm font-semibold text-white hover:bg-brand-700"
          >
            Search
          </button>
        </form>
        <nav aria-label="Main">
          <ul className="flex gap-6 text-sm font-medium">
            {links.map((link) => (
              <li key={link.href}>
                <Link href={link.href} className="text-brand-900 hover:text-brand-600">
                  {link.label}
                </Link>
              </li>
            ))}
            <li>
              <AccountLink />
            </li>
          </ul>
        </nav>
      </div>
    </header>
  );
}

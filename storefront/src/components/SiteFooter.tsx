import Link from 'next/link';

/** The footer: the made-up company's pages and a note that none of it is real. */
export function SiteFooter() {
  return (
    <footer className="mt-16 border-t border-brand-100 bg-brand-50">
      <div className="mx-auto flex max-w-6xl flex-col gap-3 px-4 py-8 text-sm text-brand-900 sm:flex-row sm:items-center sm:justify-between">
        <p>Mimic Hire is a made-up company in a practice project. Nothing here can be hired.</p>
        <nav aria-label="Footer">
          <ul className="flex flex-wrap gap-4">
            <li>
              <Link href="/how-hiring-works" className="underline hover:text-brand-600">
                How hiring works
              </Link>
            </li>
            <li>
              <Link href="/deposits" className="underline hover:text-brand-600">
                Deposits and cancelling
              </Link>
            </li>
            <li>
              <Link href="/privacy" className="underline hover:text-brand-600">
                Privacy
              </Link>
            </li>
            <li>
              <Link href="/terms" className="underline hover:text-brand-600">
                Terms
              </Link>
            </li>
          </ul>
        </nav>
      </div>
    </footer>
  );
}

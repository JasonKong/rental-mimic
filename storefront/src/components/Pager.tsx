import Link from 'next/link';
import type { ListChoice } from '@/lib/choice';

/** Previous and next links between the pages of a list, keeping the search. */
export function Pager({
  path,
  page,
  pages,
  search,
  filter,
}: {
  path: string;
  page: number;
  pages: number;
  search?: string;
  /** The branch and dates the list is filtered by, kept from page to page. */
  filter?: ListChoice | null;
}) {
  if (pages <= 1) {
    return null;
  }

  const href = (to: number) => {
    const query = new URLSearchParams();
    if (search) {
      query.set('q', search);
    }

    if (filter) {
      query.set('branch', filter.branch);
      query.set('from', filter.from);
      query.set('to', filter.to);
      query.set('hideNone', '1');
    }

    if (to > 1) {
      query.set('page', String(to));
    }

    const text = query.toString();
    return text ? `${path}?${text}` : path;
  };

  return (
    <nav aria-label="Pages" className="mt-8 flex items-center gap-6">
      {page > 1 ? (
        <Link href={href(page - 1)} rel="prev" className="font-semibold text-brand-700 underline">
          Previous page
        </Link>
      ) : null}
      <span>
        Page {page} of {pages}
      </span>
      {page < pages ? (
        <Link href={href(page + 1)} rel="next" className="font-semibold text-brand-700 underline">
          Next page
        </Link>
      ) : null}
    </nav>
  );
}

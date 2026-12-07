import Link from 'next/link';

export interface Crumb {
  label: string;
  href?: string;
}

/** Where a page sits, its links first and the page itself last, not a link. */
export function Breadcrumbs({ trail }: { trail: Crumb[] }) {
  return (
    <nav aria-label="Breadcrumb" className="text-sm">
      <ol className="flex flex-wrap gap-2">
        {trail.map((crumb) => (
          <li key={crumb.label}>
            {crumb.href === undefined ? (
              <span aria-current="page">{crumb.label}</span>
            ) : (
              <>
                <Link href={crumb.href} className="underline hover:text-brand-600">
                  {crumb.label}
                </Link>
                <span aria-hidden="true"> ›</span>
              </>
            )}
          </li>
        ))}
      </ol>
    </nav>
  );
}

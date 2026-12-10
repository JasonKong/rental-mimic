import { choicePath, readChoice } from './booking';

/** What a visitor asked a list of products for (M18): a branch and a period, and whether to hide what is not free. */
export interface ListChoice {
  branch: string;
  from: string;
  to: string;
}

/** The branch and period in an address, when all three are there and fit; and `hideNone=1`. */
export function readListChoice(search: string): { choice: ListChoice | null; hideNone: boolean } {
  const parsed = readChoice(search);
  const hideNone = new URLSearchParams(search).get('hideNone') === '1';
  return {
    choice:
      parsed.branch && parsed.from && parsed.to
        ? { branch: parsed.branch, from: parsed.from, to: parsed.to }
        : null,
    hideNone,
  };
}

/**
 * The address of a list with a new choice: the search stays, the page goes back to the first, and
 * an empty choice takes the choice out.
 */
export function listHref(
  path: string,
  current: URLSearchParams,
  choice: ListChoice | null,
  hideNone: boolean,
): string {
  const params = new URLSearchParams();
  const search = current.get('q');
  if (search) {
    params.set('q', search);
  }

  if (choice) {
    params.set('branch', choice.branch);
    params.set('from', choice.from);
    params.set('to', choice.to);
    if (hideNone) {
      params.set('hideNone', '1');
    }
  }

  const query = params.toString();
  return query ? `${path}?${query}` : path;
}

/** A product's address, with the list's choice in it so the booking panel starts with it. */
export function productHrefWith(href: string, choice: ListChoice | null): string {
  return choice ? choicePath(href, choice) : href;
}

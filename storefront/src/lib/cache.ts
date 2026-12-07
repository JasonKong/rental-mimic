import { connection } from 'next/server';

/** How long a cached read lives when no notice drops it first: an hour. */
export const cacheSeconds = 3600;

/**
 * The cache tags of what the storefront shows. The API names them when the back office changes
 * something (its StorefrontTags), and the storefront drops every read that carries one. They are
 * coarse: a product's change can move it between categories and change the counts, so it drops
 * the category reads anyway.
 */
export const tags = {
  categories: 'categories',
  products: 'products',
  branches: 'branches',
} as const;

/** Every tag, as the revalidate hook accepts them. */
export const knownTags: readonly string[] = Object.values(tags);

/**
 * The fetch options of a cached API read, tagged with what it shows. Reading one also makes the
 * page render per request: the API is not there when the storefront is built.
 */
export async function cachedRead(...readTags: string[]): Promise<RequestInit> {
  await connection();
  return { cache: 'force-cache', next: { revalidate: cacheSeconds, tags: readTags } };
}

/** A read the API did not answer as expected. The page shows the error page, not a guess. */
export class ApiReadError extends Error {
  constructor(what: string, status: number) {
    super(`Reading ${what} from the API failed with status ${status}.`);
    this.name = 'ApiReadError';
  }
}

/** A slug as the API makes them; anything else cannot name a page, so it is not asked for. */
export function isSlug(value: string): boolean {
  return value.length <= 60 && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(value);
}

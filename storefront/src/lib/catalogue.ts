import { connection } from 'next/server';
import {
  getPublicProduct,
  listPublicCategories,
  listPublicProducts,
  searchPublicAvailableProducts,
} from '@/api/endpoints';
import type {
  PagedResultOfPublicProductSummary,
  PublicCategory,
  PublicProduct,
  PublicProductSummary,
  PublicSubcategory,
} from '@/api/model';
import { ApiReadError, cachedRead, isSlug, tags } from './cache';
import { type ListChoice, readListChoice } from './choice';

/** Products on one page of a category. */
export const pageSize = 24;

/** The category tree: the top-level categories with an active product, and their subcategories. */
export async function getCategories(): Promise<PublicCategory[]> {
  const response = await listPublicCategories(await cachedRead(tags.categories));
  if (response.status !== 200) {
    throw new ApiReadError('the categories', response.status);
  }

  return response.data;
}

/** Where a category sits: itself, its parent if it is a subcategory, and its subcategories if not. */
export interface CategoryPlace {
  category: PublicCategory | PublicSubcategory;
  parent: PublicCategory | null;
  children: PublicSubcategory[];
}

/** A top-level category or a subcategory by its slug; null when the tree has no such category. */
export async function findCategory(slug: string): Promise<CategoryPlace | null> {
  if (!isSlug(slug)) {
    return null;
  }

  for (const top of await getCategories()) {
    if (top.slug === slug) {
      return { category: top, parent: null, children: top.children };
    }

    const child = top.children.find((each) => each.slug === slug);
    if (child !== undefined) {
      return { category: child, parent: top, children: [] };
    }
  }

  return null;
}

/**
 * One page of a category's active products in name order, or of every category's when
 * `category` is undefined. A search ranks its results and is read fresh each time:
 * caching every phrase a visitor types would fill the cache with reads nobody repeats.
 */
export async function getProducts(
  category: string | undefined,
  page: number,
  search?: string,
): Promise<PagedResultOfPublicProductSummary> {
  const q = search?.trim() || undefined;
  let options: RequestInit;
  if (q === undefined) {
    options = await cachedRead(tags.products, tags.categories);
  } else {
    await connection();
    options = { cache: 'no-store' };
  }

  const response = await listPublicProducts({ category, q, page, pageSize }, options);
  if (response.status !== 200) {
    throw new ApiReadError(`the products in ${category ?? 'all categories'}`, response.status);
  }

  return response.data;
}

/**
 * One page of only the products with a unit free for a visitor's branch and dates (M22), filtered
 * by the API before it pages. Null when the API cannot answer for them, such as a closed day; the
 * list then shows everything and the browser says why.
 */
export async function getAvailableProducts(
  choice: ListChoice,
  category: string | undefined,
  page: number,
  search?: string,
): Promise<PagedResultOfPublicProductSummary | null> {
  await connection();
  const response = await searchPublicAvailableProducts(
    { ...choice, category, q: search?.trim() || undefined, page, pageSize },
    { cache: 'no-store' },
  );
  const status: number = response.status;
  if (status === 400) {
    return null;
  }

  if (response.status !== 200) {
    throw new ApiReadError('the products free for these dates', status);
  }

  return response.data;
}

/** The choice to filter a list by, from its address: only when hiding what is not available. */
export function filterFrom(
  query: Record<string, string | string[] | undefined>,
): ListChoice | null {
  const params = new URLSearchParams();
  for (const name of ['branch', 'from', 'to', 'hideNone']) {
    const value = firstOf(query[name]);
    if (value !== undefined) {
      params.set(name, value);
    }
  }

  const { choice, hideNone } = readListChoice(params.toString());
  return hideNone ? choice : null;
}

/** The most products the sitemap lists, 50,000 being the most one sitemap may hold. */
export const sitemapProductLimit = 45_000;

/**
 * Every active product, for the sitemap: read a hundred at a time, the most the API gives in one
 * page, and cached like the category pages.
 */
export async function getAllProducts(): Promise<PublicProductSummary[]> {
  const all: PublicProductSummary[] = [];
  const options = await cachedRead(tags.products, tags.categories);
  for (let page = 1; all.length < sitemapProductLimit; page++) {
    const response = await listPublicProducts({ page, pageSize: 100 }, options);
    if (response.status !== 200) {
      throw new ApiReadError('the products', response.status);
    }

    all.push(...response.data.items);
    if (response.data.items.length === 0 || all.length >= response.data.total) {
      break;
    }
  }

  return all.slice(0, sitemapProductLimit);
}

/** One active product with its categories, specifications and pictures; null when there is none. */
export async function getProduct(slug: string): Promise<PublicProduct | null> {
  if (!isSlug(slug)) {
    return null;
  }

  const response = await getPublicProduct(slug, await cachedRead(tags.products, tags.categories));
  if (response.status === 404) {
    return null;
  }

  if (response.status !== 200) {
    throw new ApiReadError(`the product ${slug}`, response.status);
  }

  return response.data;
}

/** A page number from the address bar: a whole number from 1, or 1 for anything else. */
export function pageFrom(value: string | string[] | undefined): number {
  const text = Array.isArray(value) ? value[0] : value;
  return text !== undefined && /^[1-9][0-9]{0,4}$/.test(text) ? Number(text) : 1;
}

/** The first value of a search parameter, if it has one. */
export function firstOf(value: string | string[] | undefined): string | undefined {
  return Array.isArray(value) ? value[0] : value;
}

/** The longest search the API takes; the search box and the address are cut to it. */
export const maxSearchLength = 80;

/** A search from the address bar: trimmed and cut to the longest the API takes; undefined when empty. */
export function searchFrom(value: string | string[] | undefined): string | undefined {
  const text = firstOf(value)?.trim().slice(0, maxSearchLength).trimEnd();
  return text ? text : undefined;
}

/** Where a product's page is: under its own subcategory. */
export function productHref(product: { slug: string; category: { slug: string } }): string {
  return `/equipment/${product.category.slug}/${product.slug}`;
}

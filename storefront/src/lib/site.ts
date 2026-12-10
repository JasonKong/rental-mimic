import type { Metadata } from 'next';
import { connection } from 'next/server';

export const siteName = 'Mimic Hire';
export const defaultTitle = 'Mimic Hire: equipment hire';
export const defaultDescription =
  'Browse the equipment Mimic Hire, a made-up hire company, has at its branches.';

/** Where the storefront runs in development, when `SITE_URL` is not set. */
const developmentUrl = 'http://localhost:5190';

/**
 * The address visitors reach the storefront at (`SITE_URL`): canonical URLs, Open Graph, the
 * sitemap and robots.txt are built on it. It is read when a page is asked for, not when the
 * storefront is built, so one image runs anywhere; the request's own Host header is never used,
 * since a visitor can send any.
 */
export async function siteUrl(): Promise<URL> {
  await connection();
  return parseSiteUrl(process.env.SITE_URL || developmentUrl);
}

/**
 * Whether search engines may index the site. A public demo sets `NO_INDEX=true` (M14): robots.txt
 * then disallows everything and every page says `noindex`. Read when a page is asked for, like
 * `SITE_URL`.
 */
export function indexingAllowed(): boolean {
  return process.env.NO_INDEX !== 'true';
}

/** The origin of an absolute http or https URL; anything else is a mistake in the settings. */
export function parseSiteUrl(value: string): URL {
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new Error(`SITE_URL must be an absolute http or https URL, not "${value}".`);
  }

  if (url.protocol !== 'http:' && url.protocol !== 'https:') {
    throw new Error(`SITE_URL must be an absolute http or https URL, not "${value}".`);
  }

  return new URL(url.origin);
}

export interface PageImage {
  url: string;
  width: number;
  height: number;
  altText: string;
}

/** The picture a page without one of its own is shared with (M18): a made-up card in `public/`. */
export const defaultImage: PageImage = {
  url: '/og-default.png',
  width: 1200,
  height: 630,
  altText: 'Mimic Hire, equipment hire, a made-up company',
};

export interface PageInfo {
  /** The page's own title; the layout adds the site's name. Leave it out for the home page. */
  title?: string;
  description: string;
  /** The page's canonical path, with any query that makes it a page of its own. */
  path: string;
  image?: PageImage | null;
  /** True for a page search engines should follow but not list, such as a search's results. */
  noIndex?: boolean;
}

/**
 * A page's title, description, canonical URL and Open Graph tags. The URLs are paths: the root
 * layout's `metadataBase` makes them absolute. A page's `openGraph` replaces the layout's whole,
 * so each one carries the site's name and locale again.
 */
export function pageMetadata({ title, description, path, image, noIndex }: PageInfo): Metadata {
  const picture = image ?? defaultImage;
  const shownTitle = title === undefined ? defaultTitle : `${title} · ${siteName}`;
  return {
    ...(title === undefined ? {} : { title }),
    description,
    alternates: { canonical: path },
    openGraph: {
      type: 'website',
      siteName,
      locale: 'en_NZ',
      url: path,
      title: shownTitle,
      description,
      images: [
        { url: picture.url, width: picture.width, height: picture.height, alt: picture.altText },
      ],
    },
    twitter: {
      card: image ? 'summary' : 'summary_large_image',
      title: shownTitle,
      description,
      images: [{ url: picture.url, alt: picture.altText }],
    },
    ...(noIndex ? { robots: { index: false, follow: true } } : {}),
  };
}

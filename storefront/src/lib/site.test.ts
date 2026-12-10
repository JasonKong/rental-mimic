// @vitest-environment node
import { afterEach, describe, expect, it, vi } from 'vitest';
import { pageMetadata, parseSiteUrl, siteUrl } from './site';

vi.mock('next/server', () => ({ connection: vi.fn(async () => undefined) }));

afterEach(() => vi.unstubAllEnvs());

describe('the site address', () => {
  it('is SITE_URL when a page is asked for, as an origin', async () => {
    vi.stubEnv('SITE_URL', 'https://hire.example.nz/ignored/path?x=1');

    expect((await siteUrl()).href).toBe('https://hire.example.nz/');
  });

  it('is the development address without SITE_URL', async () => {
    vi.stubEnv('SITE_URL', '');

    expect((await siteUrl()).href).toBe('http://localhost:5190/');
  });

  it.each(['hire.example.nz', 'ftp://hire.example.nz', '/relative'])('turns down %s', (value) => {
    expect(() => parseSiteUrl(value)).toThrow('SITE_URL must be an absolute http or https URL');
  });
});

describe('page metadata', () => {
  it('gives a page its canonical path and Open Graph tags', () => {
    expect(
      pageMetadata({
        title: 'Mini excavator hire',
        description: 'A small excavator.',
        path: '/equipment/excavators/mini-excavator',
        image: { url: '/api/public/images/a.png', width: 480, height: 360, altText: 'The front.' },
      }),
    ).toEqual({
      title: 'Mini excavator hire',
      description: 'A small excavator.',
      alternates: { canonical: '/equipment/excavators/mini-excavator' },
      openGraph: {
        type: 'website',
        siteName: 'Mimic Hire',
        locale: 'en_NZ',
        url: '/equipment/excavators/mini-excavator',
        title: 'Mini excavator hire · Mimic Hire',
        description: 'A small excavator.',
        images: [{ url: '/api/public/images/a.png', width: 480, height: 360, alt: 'The front.' }],
      },
      twitter: {
        card: 'summary',
        title: 'Mini excavator hire · Mimic Hire',
        description: 'A small excavator.',
        images: [{ url: '/api/public/images/a.png', alt: 'The front.' }],
      },
    });
  });

  it('shares a page with no picture of its own with the default card', () => {
    const meta = pageMetadata({ title: 'Terms', description: 'T.', path: '/terms' });

    expect(meta.openGraph?.images).toEqual([
      {
        url: '/og-default.png',
        width: 1200,
        height: 630,
        alt: 'Mimic Hire, equipment hire, a made-up company',
      },
    ]);
    expect(meta.twitter).toMatchObject({
      card: 'summary_large_image',
      title: 'Terms · Mimic Hire',
    });
  });

  it('leaves the home page its default title, and keeps a search out of the index', () => {
    const home = pageMetadata({ description: 'Hire.', path: '/' });
    expect(home.title).toBeUndefined();
    expect(home.openGraph?.title).toBe('Mimic Hire: equipment hire');
    expect(home.robots).toBeUndefined();

    expect(
      pageMetadata({ title: 'Loaders', description: 'L.', path: '/x', noIndex: true }).robots,
    ).toEqual({
      index: false,
      follow: true,
    });
  });
});

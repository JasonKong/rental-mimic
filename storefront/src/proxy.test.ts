// @vitest-environment node
import { NextRequest } from 'next/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { config, proxy, shopCookies, visitorAddress } from './proxy';

function request(path: string, headers: Record<string, string> = {}) {
  return new NextRequest(new URL(path, 'http://localhost:5190'), { headers });
}

/** The value a rewritten request carries for `name`, or null when the proxy does not set it. */
function passedOn(response: Response, name: string) {
  const overridden = response.headers.get('x-middleware-override-headers')?.split(',') ?? [];
  return overridden.includes(name) ? response.headers.get(`x-middleware-request-${name}`) : null;
}

describe('proxy', () => {
  afterEach(() => vi.unstubAllEnvs());

  it('passes only the public and shop APIs on, to the API named at request time', () => {
    vi.stubEnv('API_URL', 'http://api.test:8080');

    const response = proxy(request('/api/public/products?category=excavators&page=2'));
    const shop = proxy(request('/api/shop/me'));

    expect(config.matcher).toEqual(['/api/public/:path*', '/api/shop/:path*']);
    expect(response.headers.get('x-middleware-rewrite')).toBe(
      'http://api.test:8080/api/public/products?category=excavators&page=2',
    );
    expect(shop.headers.get('x-middleware-rewrite')).toBe('http://api.test:8080/api/shop/me');
  });

  it("passes the customer's session on to the shop API, and no other cookie", () => {
    const response = proxy(
      request('/api/shop/me', {
        cookie: 'rm_auth=staff; theme=dark; rm_shop=chunks-2; rm_shopC1=abc; rm_shopC2=d%3De',
      }),
    );

    expect(passedOn(response, 'cookie')).toBe('rm_shop=chunks-2; rm_shopC1=abc; rm_shopC2=d%3De');
  });

  it("sends no cookie to the shop API without the customer's session, nor the session to the public API", () => {
    expect(
      passedOn(proxy(request('/api/shop/me', { cookie: 'rm_auth=staff' })), 'cookie'),
    ).toBeNull();
    expect(
      passedOn(proxy(request('/api/public/categories', { cookie: 'rm_shop=x' })), 'cookie'),
    ).toBeNull();
  });

  it('keeps only the session cookies from a Cookie header', () => {
    expect(shopCookies('rm_shopper=x;rm_shop=a ;  rm_shopC1=b; rm_auth=c')).toBe(
      'rm_shop=a; rm_shopC1=b',
    );
    expect(shopCookies(null)).toBe('');
  });

  it('adds the storefront token and the visitor, and drops cookies and headers a visitor sent', () => {
    vi.stubEnv('API_TOKEN', 'made-up-token');

    const response = proxy(
      request('/api/public/categories', {
        cookie: 'rm_auth=stolen',
        'x-forwarded-for': '198.51.100.4, 203.0.113.9',
        'x-storefront-token': 'guessed',
        'x-storefront-visitor': '192.0.2.1',
      }),
    );

    expect(passedOn(response, 'x-storefront-token')).toBe('made-up-token');
    expect(passedOn(response, 'x-storefront-visitor')).toBe('203.0.113.9');
    expect(passedOn(response, 'cookie')).toBeNull();
  });

  it('sends no token or visitor when the storefront has no token', () => {
    vi.stubEnv('API_TOKEN', '');

    const response = proxy(
      request('/api/public/categories', {
        'x-storefront-token': 'guessed',
        'x-storefront-visitor': '192.0.2.1',
      }),
    );

    expect(passedOn(response, 'x-storefront-token')).toBeNull();
    expect(passedOn(response, 'x-storefront-visitor')).toBeNull();
  });

  it('names the last forwarded address as the visitor', () => {
    expect(visitorAddress(request('/', { 'x-forwarded-for': '198.51.100.4' }))).toBe(
      '198.51.100.4',
    );
    expect(visitorAddress(request('/', { 'x-forwarded-for': ' 198.51.100.4 ,203.0.113.9 ' }))).toBe(
      '203.0.113.9',
    );
    expect(visitorAddress(request('/'))).toBe('unknown');
  });
});

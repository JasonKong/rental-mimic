// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { GET } from './route';

describe('GET /health', () => {
  it('answers ok and is not cached', async () => {
    const response = GET();

    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ status: 'ok' });
    expect(response.headers.get('cache-control')).toBe('no-store');
  });
});

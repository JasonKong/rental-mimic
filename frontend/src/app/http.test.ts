import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiFetch } from './http';

function respond(status: number, body?: unknown, contentType = 'application/json') {
  const fetchMock = vi.fn<typeof fetch>().mockResolvedValue(
    new Response(body === undefined ? null : JSON.stringify(body), {
      status,
      headers: body === undefined ? {} : { 'Content-Type': contentType },
    }),
  );
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('apiFetch', () => {
  it('returns the parsed body and sends the session cookie', async () => {
    const fetchMock = respond(200, { status: 'ok' });

    const body = await apiFetch<{ status: string }>('/api/health', { method: 'GET' });

    expect(body).toEqual({ status: 'ok' });
    const [url, init] = fetchMock.mock.calls[0]!;
    expect(String(url)).toBe(new URL('/api/health', window.location.href).toString());
    expect(init?.credentials).toBe('same-origin');
    expect(new Headers(init?.headers).get('Accept')).toContain('application/problem+json');
  });

  it('keeps the headers the generated client sets, such as If-Match', async () => {
    const fetchMock = respond(200, {});

    await apiFetch('/api/branches/1', { method: 'PUT', headers: { 'If-Match': '"AAAAAAAAB9E="' } });

    expect(new Headers(fetchMock.mock.calls[0]![1]?.headers).get('If-Match')).toBe(
      '"AAAAAAAAB9E="',
    );
  });

  it('returns undefined for an empty response such as 204', async () => {
    respond(204);

    await expect(apiFetch('/api/auth/logout', { method: 'POST' })).resolves.toBeUndefined();
  });

  it('throws an ApiError with the problem code and field errors', async () => {
    respond(
      400,
      {
        status: 400,
        code: 'VALIDATION_FAILED',
        title: 'One or more fields are invalid.',
        errors: { 'days[0].closesAt': ['Closing time must be after opening time.'] },
      },
      'application/problem+json',
    );

    const error = await apiFetch('/api/branches/1/opening-hours', { method: 'PUT' }).catch(
      (e: unknown) => e,
    );

    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(400);
    expect(apiError.code).toBe('VALIDATION_FAILED');
    expect(apiError.message).toBe('One or more fields are invalid.');
    expect(apiError.fieldErrors).toEqual({
      'days[0].closesAt': ['Closing time must be after opening time.'],
    });
  });

  it('gives an error without a problem body the code UNKNOWN', async () => {
    respond(502, undefined);

    const error = (await apiFetch('/api/regions').catch((e: unknown) => e)) as ApiError;

    expect(error.status).toBe(502);
    expect(error.code).toBe('UNKNOWN');
    expect(error.fieldErrors).toEqual({});
  });
});

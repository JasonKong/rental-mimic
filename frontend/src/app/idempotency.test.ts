import { renderHook } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ApiError } from './http';
import { useIdempotencyKeys } from './idempotency';

const problem = (status: number) => new ApiError({ status, code: 'X', title: 'Refused.' });

describe('idempotency keys', () => {
  it('keeps the key for a retry of the same request when the API was not reached', () => {
    const keys = renderHook(() => useIdempotencyKeys()).result.current;
    const first = keys.keyFor({ version: 'A', units: [1] });

    keys.settle(new TypeError('Failed to fetch'));
    expect(keys.keyFor({ version: 'A', units: [1] })).toBe(first);

    keys.settle(problem(503));
    expect(keys.keyFor({ version: 'A', units: [1] })).toBe(first);
    expect(first).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('starts a new key for a different request, and after any answer from the API', () => {
    const keys = renderHook(() => useIdempotencyKeys()).result.current;
    const first = keys.keyFor({ version: 'A' });

    const changed = keys.keyFor({ version: 'B' });
    expect(changed).not.toBe(first);

    keys.settle(problem(400));
    const afterRefusal = keys.keyFor({ version: 'B' });
    expect(afterRefusal).not.toBe(changed);

    keys.settle();
    expect(keys.keyFor({ version: 'B' })).not.toBe(afterRefusal);
  });
});

import { describe, expect, it } from 'vitest';
import { describeError, toNamePath } from './errors';
import { ApiError } from './http';

describe('toNamePath', () => {
  it.each([
    ['email', ['email']],
    ['regionId', ['regionId']],
    ['days[0].closesAt', ['days', 0, 'closesAt']],
    ['lines[2].items[10].quantity', ['lines', 2, 'items', 10, 'quantity']],
    ['days', ['days']],
  ])('turns %s into an antd name path', (field, expected) => {
    expect(toNamePath(field)).toEqual(expected);
  });
});

describe('describeError', () => {
  it('uses the problem title and detail', () => {
    const error = new ApiError({
      status: 412,
      code: 'STALE_VERSION',
      title: 'The record has changed since you loaded it.',
      detail: 'Reload it and apply your change again.',
    });

    expect(describeError(error)).toEqual({
      title: 'The record has changed since you loaded it.',
      detail: 'Reload it and apply your change again.',
    });
  });

  it('explains a failed connection', () => {
    expect(describeError(new TypeError('Failed to fetch')).title).toBe(
      'The server cannot be reached.',
    );
  });
});

import { describe, expect, it } from 'vitest';
import { fieldErrorsOf, problemCode, readId, readText, safeNext, signInPath } from './account';

describe('safeNext', () => {
  it.each([
    ['/equipment/excavators', '/equipment/excavators'],
    ['/account?tab=details', '/account?tab=details'],
    [undefined, '/account'],
    ['', '/account'],
    ['https://elsewhere.example/', '/account'],
    ['//elsewhere.example/', '/account'],
    ['/\\elsewhere.example/', '/account'],
    ['javascript:alert(1)', '/account'],
  ])('goes from %j to %j', (value, expected) => {
    expect(safeNext(value)).toBe(expected);
  });

  it('takes the first of several', () => {
    expect(safeNext(['/branches', '/equipment'])).toBe('/branches');
  });
});

describe('signInPath', () => {
  it('comes back to the path afterwards', () => {
    expect(signInPath('/account?x=1')).toBe('/account/sign-in?next=%2Faccount%3Fx%3D1');
  });
});

describe('readId and readText', () => {
  it.each([
    ['42', 42],
    ['0', undefined],
    ['-1', undefined],
    ['4.2', undefined],
    ['12abc', undefined],
    ['2147483648', undefined],
    [undefined, undefined],
  ])('reads %j as %j', (value, expected) => {
    expect(readId(value)).toBe(expected);
  });

  it('reads a token as it is, and nothing when it is empty', () => {
    expect(readText('a-B_9')).toBe('a-B_9');
    expect(readText('')).toBeUndefined();
    expect(readText(['first', 'second'])).toBe('first');
  });
});

describe('fieldErrorsOf and problemCode', () => {
  it('reads the field errors and the code of a problem', () => {
    const problem = {
      code: 'VALIDATION_FAILED',
      errors: { email: ['Enter your email address.'], name: null },
    };

    expect(fieldErrorsOf(problem)).toEqual({ email: ['Enter your email address.'] });
    expect(problemCode(problem)).toBe('VALIDATION_FAILED');
  });

  it('finds nothing in an answer without them', () => {
    expect(fieldErrorsOf(undefined)).toEqual({});
    expect(problemCode(undefined)).toBeUndefined();
  });
});

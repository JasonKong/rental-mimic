import { describe, expect, it } from 'vitest';
import { isOrderNumber, statusText } from './orders';

describe('orders', () => {
  it('names each status as a customer reads it', () => {
    expect(statusText('Reserved')).toBe('Reserved');
    expect(statusText('OnRent')).toBe('On hire');
    expect(statusText('Closed')).toBe('Completed');
  });

  it('takes only an order number as the API makes them', () => {
    expect(isOrderNumber('AKL01-000042')).toBe(true);
    expect(isOrderNumber('../cart')).toBe(false);
    expect(isOrderNumber('akl01-000042')).toBe(false);
    expect(isOrderNumber('AKL01-')).toBe(false);
  });
});

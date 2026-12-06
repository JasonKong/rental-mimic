import { describe, expect, it } from 'vitest';
import { describeField, describeTime, describeUnit, formatMoney } from './quoteFormat';

const nzd = (amount: string) => ({ amount, currency: 'NZD' as const });

describe('quote formatting', () => {
  it('describes the units used, with the rate as sent', () => {
    expect(
      describeUnit({ unit: 'Week', count: 1, rate: nzd('640.00'), amount: nzd('640.00') }),
    ).toBe('1 × week at 640.00');
    expect(
      describeUnit({ unit: 'Day', count: 2, rate: nzd('160.00'), amount: nzd('320.00') }),
    ).toBe('2 × days at 160.00');
    expect(
      describeUnit({ unit: 'HalfDay', count: 1, rate: nzd('30.00'), amount: nzd('30.00') }),
    ).toBe('1 × half day at 30.00');
  });

  it('describes the chargeable time', () => {
    expect(describeTime({ isHalfDay: true, chargeableDays: 0 })).toBe('Half day');
    expect(describeTime({ isHalfDay: false, chargeableDays: 1 })).toBe('1 day');
    expect(describeTime({ isHalfDay: false, chargeableDays: 9 })).toBe('9 days');
  });

  it('shows money as the API sends it', () => {
    expect(formatMoney(nzd('1234.50'))).toBe('NZD 1234.50');
  });

  it('names the input a field error belongs to', () => {
    expect(describeField('returnAt')).toBe('Return');
    expect(describeField('lines[1].productId')).toBe('Line 2');
    expect(describeField('somethingElse')).toBe('somethingElse');
  });
});

import { describe, expect, it } from 'vitest';
import {
  describeEventData,
  formatClock,
  formatOrderClock,
  formatOrderTime,
  isOverdue,
} from './orderFormat';

describe('order times', () => {
  it.each([
    ['2027-03-02T08:00:00+13:00', 'Tue 2 Mar 2027, 8:00 am'],
    ['2027-03-02T17:30:00+11:00', 'Tue 2 Mar 2027, 5:30 pm'],
    ['2027-03-01T23:59:59.1234567+13:00', 'Mon 1 Mar 2027, 11:59 pm'],
    ['2027-03-01T09:00:00Z', 'Mon 1 Mar 2027, 9:00 am'],
  ])('shows %s as the branch clock showed it', (instant, shown) => {
    expect(formatOrderTime(instant)).toBe(shown);
  });

  it('shows the time of day alone', () => {
    expect(formatOrderClock('2027-03-02T17:30:00+11:00')).toBe('5:30 pm');
    expect(formatOrderClock('2027-03-02T00:05:00+13:00')).toBe('12:05 am');
  });
});

describe('order event details', () => {
  it('describes what an event recorded', () => {
    expect(
      describeEventData({
        total: { amount: '621.00', currency: 'NZD' },
        units: ['EXC-0001', 'EXC-0002'],
        swaps: [{ from: 'EXC-0002', to: 'EXC-0003' }],
        damaged: ['EXC-0003'],
        reason: 'Customer postponed the job',
      }),
    ).toEqual([
      'Total NZD 621.00',
      'Units EXC-0001, EXC-0002',
      'EXC-0003 went out instead of EXC-0002',
      'Damaged EXC-0003',
      'Reason: Customer postponed the job',
    ]);
  });

  it('gives a charge event its amount and what it is for', () => {
    expect(
      describeEventData({
        amount: { amount: '115.00', currency: 'NZD' },
        detail: 'Bent bucket teeth',
      }),
    ).toEqual(['Amount NZD 115.00', 'Bent bucket teeth']);
  });

  it('gives a deposit event its amount and what caused it', () => {
    expect(
      describeEventData({
        deposit: { amount: '50.00', currency: 'NZD' },
        reason: 'The payment provider confirmed the payment.',
      }),
    ).toEqual(['Deposit NZD 50.00', 'Reason: The payment provider confirmed the payment.']);
  });

  it('says nothing for an event without details', () => {
    expect(describeEventData(null)).toEqual([]);
    expect(describeEventData({ units: [], damaged: [], reason: null })).toEqual([]);
  });
});

describe('overdue orders', () => {
  const now = new Date('2027-03-04T04:00:00Z'); // Thursday 17:00 in Auckland.

  it.each<['OnRent' | 'Reserved' | 'Returned', string, boolean]>([
    ['OnRent', '2027-03-04T16:59:00+13:00', true],
    ['OnRent', '2027-03-04T17:00:00+13:00', false],
    ['Reserved', '2027-03-01T17:00:00+13:00', false],
    ['Returned', '2027-03-01T17:00:00+13:00', false],
  ])('an order %s due back %s is overdue: %s', (status, returnAt, overdue) => {
    expect(isOverdue({ status, returnAt }, now)).toBe(overdue);
  });
});

describe('times of day', () => {
  it.each([
    ['07:30:00', '7:30 am'],
    ['00:05:00', '12:05 am'],
    ['12:00:00', '12:00 pm'],
    ['17:00:00', '5:00 pm'],
  ])('shows %s as %s', (time, shown) => {
    expect(formatClock(time)).toBe(shown);
  });
});

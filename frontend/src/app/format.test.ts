import { describe, expect, it } from 'vitest';
import {
  formatCalendarDate,
  formatInstant,
  formatMinutes,
  formatPercent,
  formatRate,
} from './format';

describe('formatting', () => {
  it('shows a rate as a percentage', () => {
    expect(formatRate(0.15)).toBe('15%');
    expect(formatRate(0.0825)).toBe('8.25%');
  });

  it('shows a calendar date without moving it to another day', () => {
    expect(formatCalendarDate('2027-07-01')).toBe('1 Jul 2027');
    expect(formatCalendarDate('2026-12-31')).toBe('31 Dec 2026');
  });

  it('shows a percentage given in percent', () => {
    expect(formatPercent(0)).toBe('0%');
    expect(formatPercent(12.5)).toBe('12.5%');
    expect(formatPercent(7.25)).toBe('7.25%');
  });

  it.each([
    [0, 'None'],
    [45, '45 min'],
    [60, '1 h'],
    [90, '1 h 30 min'],
    [10_080, '168 h'],
  ])('shows %i minutes as %s', (minutes, expected) => {
    expect(formatMinutes(minutes)).toBe(expected);
  });

  it("shows an instant in the given zone, not the browser's", () => {
    expect(formatInstant('2027-03-01T21:00:00Z', 'Pacific/Auckland')).toBe(
      '2 Mar 2027, 10:00 am (Pacific/Auckland)',
    );
    expect(formatInstant('2027-03-01T21:00:00Z', 'Australia/Sydney')).toBe(
      '2 Mar 2027, 8:00 am (Australia/Sydney)',
    );
  });
});

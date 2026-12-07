import { describe, expect, it } from 'vitest';
import {
  dayOfWeek,
  formatChargeable,
  formatDate,
  formatLocal,
  formatMoney,
  formatRate,
  formatTime,
  localPart,
  telHref,
  weekDays,
} from './format';

describe('formatting', () => {
  it('shows a date as it is, whatever the server time zone', () => {
    expect(formatDate('2027-03-02')).toBe('Tuesday, 2 March 2027');
    expect(formatDate('2027-12-31')).toBe('Friday, 31 December 2027');
  });

  it('shows a time of day in the 12-hour clock', () => {
    expect(formatTime('07:00:00')).toBe('7:00 am');
    expect(formatTime('17:30:00')).toBe('5:30 pm');
    expect(formatTime('12:00:00')).toBe('12:00 pm');
  });

  it('makes a tel: link from a phone number as people write it', () => {
    expect(telHref('09 000 0000')).toBe('tel:090000000');
    expect(telHref('+61 (2) 0000 0000')).toBe('tel:+61200000000');
  });

  it('starts the week on Monday', () => {
    expect(weekDays[0]).toBe('Monday');
    expect(weekDays).toHaveLength(7);
  });

  it('names the day of the week of a date', () => {
    expect(dayOfWeek('2027-03-02')).toBe('Tuesday');
    expect(dayOfWeek('2027-03-07')).toBe('Sunday');
  });

  it('shows money in its currency', () => {
    expect(formatMoney({ amount: '621.00', currency: 'NZD' })).toBe('$621.00');
    expect(formatMoney({ amount: '1234.5', currency: 'NZD' })).toBe('$1,234.50');
    expect(formatMoney({ amount: '81.00', currency: 'AUD' })).toBe('A$81.00');
  });

  it("keeps an instant's time on the branch's clock", () => {
    expect(localPart('2027-03-02T08:00:00+13:00')).toBe('2027-03-02T08:00');
    expect(formatLocal('2027-03-04T17:00')).toBe('Thursday, 4 March 2027, 5:00 pm');
  });

  it('says how long a hire is charged for', () => {
    expect(formatChargeable(true, 1)).toBe('half a day');
    expect(formatChargeable(false, 1)).toBe('1 day');
    expect(formatChargeable(false, 3)).toBe('3 days');
  });

  it('shows a tax rate as a percentage', () => {
    expect(formatRate(0.15)).toBe('15%');
    expect(formatRate(0.125)).toBe('12.5%');
  });
});

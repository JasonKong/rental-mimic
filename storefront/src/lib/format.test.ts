import { describe, expect, it } from 'vitest';
import { formatDate, formatTime, telHref, weekDays } from './format';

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
});

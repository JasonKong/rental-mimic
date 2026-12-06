import { describe, expect, it } from 'vitest';
import type { WeekHours } from '../../api/model';
import { toRowField, toRows, toWeek } from './openingHours';

const weekdaysAndSaturday: WeekHours = {
  days: [
    { dayOfWeek: 'Monday', opensAt: '07:30:00', closesAt: '17:00:00' },
    { dayOfWeek: 'Tuesday', opensAt: '07:30:00', closesAt: '17:00:00' },
    { dayOfWeek: 'Wednesday', opensAt: '07:30:00', closesAt: '17:00:00' },
    { dayOfWeek: 'Thursday', opensAt: '07:30:00', closesAt: '17:00:00' },
    { dayOfWeek: 'Friday', opensAt: '07:30:00', closesAt: '17:00:00' },
    { dayOfWeek: 'Saturday', opensAt: '08:00:00', closesAt: '12:00:00' },
  ],
};

describe('opening hours grid', () => {
  it('has a row for every day, Monday first, with closed days switched off', () => {
    const rows = toRows(weekdaysAndSaturday);

    expect(rows.map((row) => row.dayOfWeek)).toEqual([
      'Monday',
      'Tuesday',
      'Wednesday',
      'Thursday',
      'Friday',
      'Saturday',
      'Sunday',
    ]);
    expect(rows[0]).toEqual({
      dayOfWeek: 'Monday',
      open: true,
      opensAt: '07:30',
      closesAt: '17:00',
    });
    expect(rows[6]).toMatchObject({ dayOfWeek: 'Sunday', open: false });
  });

  it('sends the open days only, with whole-minute times', () => {
    const rows = toRows(weekdaysAndSaturday);
    rows[1]!.open = false;

    const { week, rowOf } = toWeek(rows);

    expect(week.days.map((day) => day.dayOfWeek)).toEqual([
      'Monday',
      'Wednesday',
      'Thursday',
      'Friday',
      'Saturday',
    ]);
    expect(week.days[4]).toEqual({
      dayOfWeek: 'Saturday',
      opensAt: '08:00:00',
      closesAt: '12:00:00',
    });
    expect(rowOf).toEqual([0, 2, 3, 4, 5]);
  });

  it('turns the same week back into the same rows', () => {
    expect(toWeek(toRows(weekdaysAndSaturday)).week).toEqual(weekdaysAndSaturday);
  });

  it('moves a field error from the sent days to the grid row', () => {
    const toRow = toRowField([0, 2, 5]);

    expect(toRow(['days', 1, 'closesAt'])).toEqual(['days', 2, 'closesAt']);
    expect(toRow(['days', 2, 'opensAt'])).toEqual(['days', 5, 'opensAt']);
    expect(toRow(['days', 3, 'opensAt'])).toEqual(['days']);
    expect(toRow(['days'])).toEqual(['days']);
    expect(toRow(['name'])).toEqual(['name']);
  });
});

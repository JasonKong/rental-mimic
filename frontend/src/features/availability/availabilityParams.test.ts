import { describe, expect, it } from 'vitest';
import {
  addDays,
  addMonths,
  monthWeeks,
  readAvailabilitySearch,
  readCalendarView,
  readTimelineView,
  toCalendarParams,
  toSearchParams,
  toTimelineParams,
  todayAt,
  writeAvailabilitySearch,
  writeCalendarView,
  writeTimelineView,
} from './availabilityParams';

const query = (text: string) => new URLSearchParams(text);

describe('availability search in the URL', () => {
  it('reads every part and writes it back the same', () => {
    const text =
      'branchId=10&from=2027-03-02T08%3A00&to=2027-03-02T17%3A00&categoryId=21&q=exc&page=2&pageSize=50';
    const search = readAvailabilitySearch(query(text));

    expect(search).toEqual({
      branchId: 10,
      from: '2027-03-02T08:00',
      to: '2027-03-02T17:00',
      categoryId: 21,
      q: 'exc',
      page: 2,
      pageSize: 50,
    });
    expect(writeAvailabilitySearch(search).toString()).toBe(text);
  });

  it('ignores what is malformed and leaves out what is at its default', () => {
    const search = readAvailabilitySearch(
      query('branchId=x&from=2027-03-02T8:00&to=2027-02-29T17:00&page=0&pageSize=7'),
    );

    expect(search).toEqual({ q: '', page: 1, pageSize: 20 });
    expect(writeAvailabilitySearch(search).toString()).toBe('');
  });

  it('asks the API only once there is a branch and a period', () => {
    const search = readAvailabilitySearch(query('branchId=10&from=2027-03-02T08:00&q=%20lift%20'));
    expect(toSearchParams(search)).toBeUndefined();

    expect(toSearchParams({ ...search, to: '2027-03-02T17:00' })).toEqual({
      branchId: 10,
      from: '2027-03-02T08:00',
      to: '2027-03-02T17:00',
      q: 'lift',
      page: 1,
      pageSize: 20,
    });
  });
});

describe('calendar and timeline in the URL', () => {
  it('reads and writes the calendar month', () => {
    const view = readCalendarView(query('branchId=10&productId=50&month=2027-03'));

    expect(view).toEqual({ branchId: 10, productId: 50, month: '2027-03' });
    expect(writeCalendarView(view).toString()).toBe('branchId=10&productId=50&month=2027-03');
    expect(readCalendarView(query('month=2027-13')).month).toBeUndefined();
    expect(toCalendarParams({ branchId: 10 }, '2027-03')).toBeUndefined();
    expect(toCalendarParams(view, '2027-03')).toEqual({
      branchId: 10,
      productId: 50,
      month: '2027-03',
    });
  });

  it('reads one or two weeks of timeline, one week unless it says 14', () => {
    expect(readTimelineView(query('start=2027-03-01&days=14'))).toEqual({
      start: '2027-03-01',
      days: 14,
    });
    expect(readTimelineView(query('start=2027-02-30&days=30'))).toEqual({ days: 7 });
    expect(
      writeTimelineView({ branchId: 10, productId: 50, start: '2027-03-01', days: 7 }).toString(),
    ).toBe('branchId=10&productId=50&start=2027-03-01');
  });

  it('asks for the timeline from midnight to midnight on the branch clock', () => {
    expect(toTimelineParams({ branchId: 10, productId: 50, days: 14 }, '2027-03-29')).toEqual({
      branchId: 10,
      productId: 50,
      from: '2027-03-29T00:00',
      to: '2027-04-12T00:00',
    });
    expect(toTimelineParams({ productId: 50, days: 7 }, '2027-03-29')).toBeUndefined();
  });
});

describe('calendar arithmetic', () => {
  it('adds days and months across the ends of months and years', () => {
    expect(addDays('2027-02-27', 2)).toBe('2027-03-01');
    expect(addDays('2027-01-01', -1)).toBe('2026-12-31');
    expect(addMonths('2027-12', 1)).toBe('2028-01');
    expect(addMonths('2027-01', -1)).toBe('2026-12');
  });

  it("knows today's date on the branch's wall calendar", () => {
    const instant = new Date('2027-03-01T12:30:00Z');

    expect(todayAt('Pacific/Auckland', instant)).toBe('2027-03-02');
    expect(todayAt('Australia/Sydney', instant)).toBe('2027-03-01');
  });

  it('lays a month out in weeks from Monday', () => {
    const march = monthWeeks('2027-03');
    expect(march).toHaveLength(5);
    expect(march[0]?.[0]).toBe('2027-03-01');
    expect(march[4]).toEqual(['2027-03-29', '2027-03-30', '2027-03-31', null, null, null, null]);

    const august = monthWeeks('2027-08');
    expect(august[0]).toEqual([null, null, null, null, null, null, '2027-08-01']);
    expect(august).toHaveLength(6);
  });
});

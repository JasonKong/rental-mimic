import { describe, expect, it } from 'vitest';
import type { TimelineBooking } from '../../api/model';
import {
  describeBooking,
  formatBranchTime,
  formatDate,
  formatDayOfMonth,
  formatMonth,
  freeLevel,
  isUntilReceived,
  localMidnight,
} from './availabilityFormat';

const hour = 3_600_000;

describe('availability formatting', () => {
  it('shows instants on the branch clock', () => {
    expect(formatBranchTime('2027-03-01T19:00:00Z', 'Pacific/Auckland')).toBe('Tue 2 Mar, 8:00 am');
    expect(formatBranchTime('2027-03-02T08:00:00+11:00', 'Australia/Sydney')).toBe(
      'Tue 2 Mar, 8:00 am',
    );
    expect(formatDate('2027-03-02')).toBe('Tue 2 Mar');
    expect(formatDayOfMonth('2027-03-02')).toBe('Tue 2');
    expect(formatMonth('2027-03')).toBe('March 2027');
  });

  it('places midnight by the offset of that day, through changes of daylight saving', () => {
    expect(new Date(localMidnight('2027-03-02', 'Pacific/Auckland')).toISOString()).toBe(
      '2027-03-01T11:00:00.000Z',
    );
    // Daylight saving ends on 4 April 2027: that day is 25 hours long.
    expect(
      localMidnight('2027-04-05', 'Pacific/Auckland') -
        localMidnight('2027-04-04', 'Pacific/Auckland'),
    ).toBe(25 * hour);
    // It starts on 26 September 2027: that day is 23 hours long.
    expect(
      localMidnight('2027-09-27', 'Pacific/Auckland') -
        localMidnight('2027-09-26', 'Pacific/Auckland'),
    ).toBe(23 * hour);
  });

  it('describes a booking with its turnaround and expiry', () => {
    const hold: TimelineBooking = {
      id: 1,
      groupId: 'a',
      kind: 'Hold',
      startAt: '2027-03-02T08:00:00+13:00',
      endAt: '2027-03-02T17:00:00+13:00',
      blockedUntil: '2027-03-02T18:30:00+13:00',
      expiresAt: '2027-03-01T22:15:00+13:00',
      note: null,
    };
    expect(describeBooking(hold, 'Pacific/Auckland')).toBe(
      'Hold: Tue 2 Mar, 8:00 am to Tue 2 Mar, 5:00 pm; turnaround until Tue 2 Mar, 6:30 pm; expires Mon 1 Mar, 10:15 pm',
    );

    const maintenance: TimelineBooking = {
      ...hold,
      kind: 'Maintenance',
      blockedUntil: hold.endAt,
      expiresAt: null,
      note: 'Annual service',
    };
    expect(describeBooking(maintenance, 'Pacific/Auckland')).toBe(
      'Maintenance (Annual service): Tue 2 Mar, 8:00 am to Tue 2 Mar, 5:00 pm',
    );

    const onItsWay: TimelineBooking = {
      ...maintenance,
      kind: 'Transfer',
      blockedUntil: '9999-12-31T13:00:00+13:00',
      note: 'TRF-00012 to HLZ01',
    };
    expect(isUntilReceived(onItsWay)).toBe(true);
    expect(describeBooking(onItsWay, 'Pacific/Auckland')).toBe(
      'Transfer (TRF-00012 to HLZ01): from Tue 2 Mar, 8:00 am, due Tue 2 Mar, 5:00 pm, until received',
    );

    const received = { ...onItsWay, blockedUntil: onItsWay.endAt };
    expect(isUntilReceived(received)).toBe(false);
    expect(describeBooking(received, 'Pacific/Auckland')).toBe(
      'Transfer (TRF-00012 to HLZ01): Tue 2 Mar, 8:00 am to Tue 2 Mar, 5:00 pm',
    );
  });

  it('says whether all, some or none of the units are free', () => {
    expect(freeLevel(3, 3)).toBe('all');
    expect(freeLevel(1, 3)).toBe('some');
    expect(freeLevel(0, 3)).toBe('none');
    expect(freeLevel(0, 0)).toBe('none');
  });
});

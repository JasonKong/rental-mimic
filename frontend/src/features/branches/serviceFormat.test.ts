import { describe, expect, it } from 'vitest';
import { addMinutes, describeDue } from './serviceFormat';

describe('describeDue', () => {
  it('says how far past or before the due date it is', () => {
    expect(describeDue(93)).toBe('93 days overdue');
    expect(describeDue(1)).toBe('1 day overdue');
    expect(describeDue(0)).toBe('Due today');
    expect(describeDue(-1)).toBe('Due in 1 day');
    expect(describeDue(-27)).toBe('Due in 27 days');
  });
});

describe('addMinutes', () => {
  it('moves a local date-time on, across midnight, in whole minutes without an offset', () => {
    expect(addMinutes('2027-03-03T08:00', 1440)).toBe('2027-03-04T08:00');
    expect(addMinutes('2027-03-03T23:30', 45)).toBe('2027-03-04T00:15');
    expect(addMinutes('2027-03-03T08:00', 240)).toBe('2027-03-03T12:00');
  });
});

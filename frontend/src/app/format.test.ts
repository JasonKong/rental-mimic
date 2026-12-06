import { describe, expect, it } from 'vitest';
import { formatMinutes, formatRate } from './format';

describe('formatting', () => {
  it('shows a rate as a percentage', () => {
    expect(formatRate(0.15)).toBe('15%');
    expect(formatRate(0.0825)).toBe('8.25%');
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
});

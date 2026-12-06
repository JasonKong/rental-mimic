import { describe, expect, it } from 'vitest';
import { readBoardView, writeBoardView } from './boardParams';

describe('board view in the URL', () => {
  it('reads the branch and the date', () => {
    expect(readBoardView(new URLSearchParams('branchId=10&date=2027-03-02'))).toEqual({
      branchId: 10,
      date: '2027-03-02',
    });
  });

  it('ignores values it cannot use', () => {
    expect(readBoardView(new URLSearchParams('branchId=x&date=2027-02-30'))).toEqual({
      branchId: undefined,
      date: undefined,
    });
  });

  it('writes only what is set', () => {
    expect(writeBoardView({ branchId: 10 }).toString()).toBe('branchId=10');
    expect(writeBoardView({ branchId: 10, date: '2027-03-02' }).toString()).toBe(
      'branchId=10&date=2027-03-02',
    );
  });
});

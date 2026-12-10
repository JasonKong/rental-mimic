import { describe, expect, it } from 'vitest';
import {
  periodDays,
  periodProblem,
  readReportFilters,
  toReportParams,
  writeReportFilters,
} from './reportFilters';

describe('report filters', () => {
  it('default to the last 30 days ending today', () => {
    expect(readReportFilters(new URLSearchParams(), '2027-03-02')).toEqual({
      branchId: undefined,
      from: '2027-02-01',
      to: '2027-03-02',
      page: 1,
    });
  });

  it('read the branch, the period and the page from the address, and ignore what is malformed', () => {
    const filters = readReportFilters(
      new URLSearchParams('branchId=10&from=2027-01-01&to=2027-03-31&page=2'),
      '2027-03-02',
    );
    expect(filters).toEqual({ branchId: 10, from: '2027-01-01', to: '2027-03-31', page: 2 });
    expect(
      readReportFilters(
        new URLSearchParams('branchId=x&from=tomorrow&to=2027-13-45&page=0'),
        '2027-03-02',
      ),
    ).toEqual({ branchId: undefined, from: '2027-02-01', to: '2027-03-02', page: 1 });
  });

  it('write the period always, the branch and the page only when set', () => {
    const base = { from: '2027-03-01', to: '2027-03-07', page: 1 };
    expect(writeReportFilters(base).toString()).toBe('from=2027-03-01&to=2027-03-07');
    expect(writeReportFilters({ ...base, branchId: 10, page: 3 }).toString()).toBe(
      'branchId=10&from=2027-03-01&to=2027-03-07&page=3',
    );
    expect(toReportParams({ ...base, branchId: 10, page: 3 })).toEqual({
      branchId: 10,
      from: '2027-03-01',
      to: '2027-03-07',
    });
  });

  it('count the days with both ends included and refuse a backwards or over-long period', () => {
    expect(periodDays({ from: '2027-03-01', to: '2027-03-07' })).toBe(7);
    expect(periodProblem({ from: '2027-03-01', to: '2027-03-07' })).toBeUndefined();
    expect(periodProblem({ from: '2027-01-01', to: '2028-01-01' })).toBeUndefined();
    expect(periodProblem({ from: '2027-01-01', to: '2028-01-02' })).toBe(
      'A report covers at most 366 days.',
    );
    expect(periodProblem({ from: '2027-03-07', to: '2027-03-01' })).toBe(
      'The period ends before it starts.',
    );
  });
});

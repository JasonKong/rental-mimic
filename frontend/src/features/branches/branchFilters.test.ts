import { describe, expect, it } from 'vitest';
import { readBranchFilters, toListParams, writeBranchFilters } from './branchFilters';

const read = (query: string) => readBranchFilters(new URLSearchParams(query));

describe('branch filters in the URL', () => {
  it('reads every filter', () => {
    expect(read('q=akl&regionId=2&active=false&page=3&pageSize=50')).toEqual({
      q: 'akl',
      regionId: 2,
      active: false,
      page: 3,
      pageSize: 50,
    });
  });

  it('starts at page 1 of 20 with no filters', () => {
    expect(read('')).toEqual({
      q: '',
      regionId: undefined,
      active: undefined,
      page: 1,
      pageSize: 20,
    });
  });

  it.each([
    ['regionId=abc', { regionId: undefined }],
    ['regionId=0', { regionId: undefined }],
    ['regionId=-1', { regionId: undefined }],
    ['regionId=1.5', { regionId: undefined }],
    ['active=yes', { active: undefined }],
    ['page=0', { page: 1 }],
    ['page=99999999999', { page: 1 }],
    ['pageSize=7', { pageSize: 20 }],
    ['q=%20%20', { q: '' }],
  ])('ignores the malformed %s', (query, expected) => {
    expect(read(query)).toMatchObject(expected);
  });

  it('writes only what is not at its default', () => {
    const params = writeBranchFilters({ q: '', page: 1, pageSize: 20 });
    expect(params.toString()).toBe('');

    const all = writeBranchFilters({
      q: ' hamilton ',
      regionId: 1,
      active: true,
      page: 2,
      pageSize: 10,
    });
    expect(all.toString()).toBe('q=hamilton&regionId=1&active=true&page=2&pageSize=10');
  });

  it('reads back what it writes', () => {
    const filters = { q: 'syd', regionId: 4, active: false, page: 5, pageSize: 100 };
    expect(readBranchFilters(writeBranchFilters(filters))).toEqual(filters);
  });

  it('asks the API only for the filters that are set', () => {
    expect(toListParams(read(''))).toEqual({ page: 1, pageSize: 20 });
    expect(toListParams(read('q=akl&active=false'))).toEqual({
      q: 'akl',
      active: false,
      page: 1,
      pageSize: 20,
    });
  });
});

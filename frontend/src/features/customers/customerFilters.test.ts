import { describe, expect, it } from 'vitest';
import {
  customerSortFrom,
  customerSortOrderOf,
  readCustomerFilters,
  toCustomerListParams,
  writeCustomerFilters,
} from './customerFilters';

const read = (query: string) => readCustomerFilters(new URLSearchParams(query));

describe('customer filters in the URL', () => {
  it('reads every filter', () => {
    expect(read('q=lee&type=Account&active=false&sort=-code&page=3&pageSize=50')).toEqual({
      q: 'lee',
      type: 'Account',
      active: false,
      sort: '-code',
      page: 3,
      pageSize: 50,
    });
  });

  it('starts at page 1 of 20, sorted by name, with no filters', () => {
    expect(read('')).toEqual({
      q: '',
      type: undefined,
      active: undefined,
      sort: undefined,
      page: 1,
      pageSize: 20,
    });
  });

  it.each([
    ['type=Corporate', { type: undefined }],
    ['type=account', { type: undefined }],
    ['sort=discount', { sort: undefined }],
    ['sort=name', { sort: undefined }],
    ['active=yes', { active: undefined }],
    ['pageSize=7', { pageSize: 20 }],
    ['page=-2', { page: 1 }],
  ])('ignores %s', (query, expected) => {
    expect(read(query)).toMatchObject(expected);
  });

  it('writes only what is not at its default', () => {
    expect(
      writeCustomerFilters({ q: ' lee ', sort: 'name', page: 1, pageSize: 20 }).toString(),
    ).toBe('q=lee');
    expect(
      writeCustomerFilters({
        q: '',
        type: 'WalkIn',
        active: true,
        sort: '-name',
        page: 2,
        pageSize: 50,
      }).toString(),
    ).toBe('type=WalkIn&active=true&sort=-name&page=2&pageSize=50');
  });

  it('asks the API for what is set', () => {
    expect(toCustomerListParams(read('q=lee&page=2'))).toEqual({ q: 'lee', page: 2, pageSize: 20 });
    expect(toCustomerListParams(read('type=Account&active=false&sort=code'))).toEqual({
      type: 'Account',
      active: false,
      sort: 'code',
      page: 1,
      pageSize: 20,
    });
  });

  it('turns the sort into column indicators and back', () => {
    expect(customerSortOrderOf(undefined, 'name')).toBe('ascend');
    expect(customerSortOrderOf(undefined, 'code')).toBeNull();
    expect(customerSortOrderOf('-code', 'code')).toBe('descend');
    expect(customerSortOrderOf('-code', 'name')).toBeNull();
    expect(customerSortFrom('code', 'ascend')).toBe('code');
    expect(customerSortFrom('name', 'descend')).toBe('-name');
    expect(customerSortFrom('name', 'ascend')).toBeUndefined();
    expect(customerSortFrom('code', null)).toBeUndefined();
    expect(customerSortFrom('email', 'ascend')).toBeUndefined();
  });
});

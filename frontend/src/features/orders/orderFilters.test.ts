import { describe, expect, it } from 'vitest';
import { readOrderFilters, toOrderListParams, writeOrderFilters } from './orderFilters';

const read = (query: string) => readOrderFilters(new URLSearchParams(query));

describe('order filters in the URL', () => {
  it('reads every filter', () => {
    expect(
      read(
        'q=akl&branchId=10&status=OnRent&source=Online&customerId=42&from=2027-03-01&to=2027-03-31&page=2&pageSize=50',
      ),
    ).toEqual({
      q: 'akl',
      branchId: 10,
      status: 'OnRent',
      source: 'Online',
      customerId: 42,
      from: '2027-03-01',
      to: '2027-03-31',
      page: 2,
      pageSize: 50,
    });
  });

  it.each([
    ['status=Open', { status: undefined }],
    ['status=onrent', { status: undefined }],
    ['source=Shop', { source: undefined }],
    ['customerId=-1', { customerId: undefined }],
    ['branchId=x', { branchId: undefined }],
    ['from=2027-02-30', { from: undefined }],
    ['to=31/03/2027', { to: undefined }],
    ['pageSize=7', { pageSize: 20 }],
  ])('ignores %s', (query, expected) => {
    expect(read(query)).toMatchObject(expected);
  });

  it('writes only what is set, and asks the API for the same', () => {
    const filters = read('status=Quote&q=%20cus%20&to=2027-04-01&page=1');
    expect(writeOrderFilters(filters).toString()).toBe('q=cus&status=Quote&to=2027-04-01');
    expect(toOrderListParams(filters)).toEqual({
      q: 'cus',
      status: 'Quote',
      to: '2027-04-01',
      page: 1,
      pageSize: 20,
    });
  });
});

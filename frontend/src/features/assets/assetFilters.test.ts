import { describe, expect, it } from 'vitest';
import { readAssetFilters, toAssetListParams, writeAssetFilters } from './assetFilters';

const read = (query: string) => readAssetFilters(new URLSearchParams(query));

describe('asset filters in the URL', () => {
  it('reads every filter', () => {
    expect(read('productId=50&branchId=10&status=UnderRepair&q=exc&page=2&pageSize=50')).toEqual({
      productId: 50,
      branchId: 10,
      status: 'UnderRepair',
      q: 'exc',
      page: 2,
      pageSize: 50,
    });
  });

  it.each([
    ['status=Lost', { status: undefined }],
    ['status=inservice', { status: undefined }],
    ['productId=0', { productId: undefined }],
    ['branchId=x', { branchId: undefined }],
  ])('ignores %s', (query, expected) => {
    expect(read(query)).toMatchObject(expected);
  });

  it('writes only what is set, and asks the API for the same', () => {
    const filters = read('branchId=10&status=Retired&q=%20sn%20&page=1');
    expect(writeAssetFilters(filters).toString()).toBe('branchId=10&status=Retired&q=sn');
    expect(toAssetListParams(filters)).toEqual({
      branchId: 10,
      status: 'Retired',
      q: 'sn',
      page: 1,
      pageSize: 20,
    });
  });
});

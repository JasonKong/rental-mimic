import { describe, expect, it } from 'vitest';
import {
  readProductFilters,
  sortFrom,
  sortOrderOf,
  toProductListParams,
  writeProductFilters,
} from './productFilters';

const read = (query: string) => readProductFilters(new URLSearchParams(query));

describe('product filters in the URL', () => {
  it('reads every filter', () => {
    expect(read('categoryId=7&q=exc&active=false&sort=-sku&page=3&pageSize=50')).toEqual({
      categoryId: 7,
      q: 'exc',
      active: false,
      sort: '-sku',
      page: 3,
      pageSize: 50,
    });
  });

  it('starts at page 1 of 20, sorted by name, with no filters', () => {
    expect(read('')).toEqual({
      categoryId: undefined,
      q: '',
      active: undefined,
      sort: undefined,
      page: 1,
      pageSize: 20,
    });
  });

  it.each([
    ['categoryId=x', { categoryId: undefined }],
    ['sort=price', { sort: undefined }],
    ['sort=name', { sort: undefined }],
    ['active=yes', { active: undefined }],
    ['pageSize=7', { pageSize: 20 }],
    ['page=0', { page: 1 }],
  ])('ignores %s', (query, expected) => {
    expect(read(query)).toMatchObject(expected);
  });

  it('writes only what is not at its default', () => {
    expect(
      writeProductFilters({ q: ' exc ', sort: 'name', page: 1, pageSize: 20 }).toString(),
    ).toBe('q=exc');
    expect(
      writeProductFilters({
        categoryId: 7,
        q: '',
        active: true,
        sort: '-name',
        page: 2,
        pageSize: 50,
      }).toString(),
    ).toBe('categoryId=7&active=true&sort=-name&page=2&pageSize=50');
  });

  it('asks the API for what is set', () => {
    expect(toProductListParams(read('q=exc&page=2'))).toEqual({ q: 'exc', page: 2, pageSize: 20 });
    expect(toProductListParams(read('categoryId=7&active=false&sort=sku'))).toEqual({
      categoryId: 7,
      active: false,
      sort: 'sku',
      page: 1,
      pageSize: 20,
    });
  });

  it('turns the sort into column indicators and back', () => {
    expect(sortOrderOf(undefined, 'name')).toBe('ascend');
    expect(sortOrderOf(undefined, 'sku')).toBeNull();
    expect(sortOrderOf('-sku', 'sku')).toBe('descend');
    expect(sortOrderOf('-sku', 'name')).toBeNull();
    expect(sortFrom('sku', 'ascend')).toBe('sku');
    expect(sortFrom('name', 'descend')).toBe('-name');
    expect(sortFrom('name', 'ascend')).toBeUndefined();
    expect(sortFrom('sku', null)).toBeUndefined();
    expect(sortFrom('category', 'ascend')).toBeUndefined();
  });
});

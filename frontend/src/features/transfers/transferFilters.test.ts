import { describe, expect, it } from 'vitest';
import { readTransferFilters, toTransferListParams, writeTransferFilters } from './transferFilters';

describe('transfer filters', () => {
  it('reads what it writes, leaving defaults out of the URL', () => {
    const filters = {
      branchId: 10,
      direction: 'In' as const,
      status: 'InTransit' as const,
      page: 2,
      pageSize: 50,
    };

    const params = writeTransferFilters(filters);

    expect(params.toString()).toBe('branchId=10&direction=In&status=InTransit&page=2&pageSize=50');
    expect(readTransferFilters(params)).toEqual(filters);
    expect(writeTransferFilters({ page: 1, pageSize: 20 }).toString()).toBe('');
  });

  it('ignores a direction without a branch, and anything malformed', () => {
    const filters = readTransferFilters(new URLSearchParams('direction=Out&status=Lost&page=zero'));

    expect(filters).toEqual({ page: 1, pageSize: 20 });
    expect(toTransferListParams(filters)).toEqual({ page: 1, pageSize: 20 });
  });
});

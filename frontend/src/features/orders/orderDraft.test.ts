import { describe, expect, it } from 'vitest';
import {
  draftOf,
  stepProblem,
  toCreateRequest,
  toQuoteRequest,
  toUpdateRequest,
  type OrderDraft,
} from './orderDraft';
import { reservedOrder } from './orderTestData';

const draft: OrderDraft = {
  branchId: 10,
  customerId: 42,
  pickupAt: '2027-03-02T08:00',
  returnAt: '2027-03-04T17:00',
  lines: [{ productId: 50, quantity: 2 }],
  notes: '  Deliver to the site gate.  ',
};

describe('order drafts', () => {
  it('start from an order on its branch clock', () => {
    expect(draftOf(reservedOrder)).toEqual({
      branchId: 10,
      customerId: 42,
      pickupAt: '2027-03-02T08:00',
      returnAt: '2027-03-04T17:00',
      lines: [{ productId: 50, quantity: 2 }],
      notes: 'Deliver to the site gate before 09:00.',
    });
  });

  it.each<[number, Partial<OrderDraft>, string | null]>([
    [0, {}, null],
    [0, { branchId: undefined }, 'Choose a branch.'],
    [0, { customerId: undefined }, 'Choose a customer.'],
    [1, {}, null],
    [1, { returnAt: undefined }, 'Choose the pickup and the return.'],
    [1, { returnAt: '2027-03-02T08:00' }, 'Return after the pickup.'],
    [2, {}, null],
    [2, { lines: [] }, 'Add a product.'],
    [3, {}, null],
  ])('step %i with %o: %s', (step, change, problem) => {
    expect(stepProblem({ ...draft, ...change }, step)).toBe(problem);
  });

  it('are priced once they have a branch, a period and a product', () => {
    expect(toQuoteRequest(draft)).toEqual({
      branchId: 10,
      customerId: 42,
      pickupAt: '2027-03-02T08:00',
      returnAt: '2027-03-04T17:00',
      lines: [{ productId: 50, quantity: 2 }],
    });
    expect(toQuoteRequest({ ...draft, customerId: undefined })).not.toHaveProperty('customerId');
    expect(toQuoteRequest({ ...draft, lines: [] })).toBeUndefined();
    expect(toQuoteRequest({ ...draft, returnAt: draft.pickupAt })).toBeUndefined();
  });

  it('become the API’s requests, with notes trimmed or left out', () => {
    expect(toCreateRequest(draft)).toEqual({
      branchId: 10,
      customerId: 42,
      pickupAt: '2027-03-02T08:00',
      returnAt: '2027-03-04T17:00',
      lines: [{ productId: 50, quantity: 2 }],
      notes: 'Deliver to the site gate.',
    });
    expect(toUpdateRequest({ ...draft, notes: '   ' })).toEqual({
      customerId: 42,
      pickupAt: '2027-03-02T08:00',
      returnAt: '2027-03-04T17:00',
      lines: [{ productId: 50, quantity: 2 }],
      notes: null,
    });
  });
});

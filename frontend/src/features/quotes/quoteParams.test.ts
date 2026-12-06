import { describe, expect, it } from 'vitest';
import { readQuoteInputs, toQuoteRequest, writeQuoteInputs } from './quoteParams';

const read = (query: string) => readQuoteInputs(new URLSearchParams(query));

describe('quote inputs in the URL', () => {
  it('reads every input', () => {
    expect(
      read(
        'branchId=10&customerId=42&from=2027-03-01T08:00&to=2027-03-04T08:00&line=50x2&line=51x1',
      ),
    ).toEqual({
      branchId: 10,
      customerId: 42,
      from: '2027-03-01T08:00',
      to: '2027-03-04T08:00',
      lines: [
        { productId: 50, quantity: 2 },
        { productId: 51, quantity: 1 },
      ],
    });
  });

  it.each([
    ['line=50', []],
    ['line=50x0', []],
    ['line=50x21', []],
    ['line=0x2', []],
    ['line=50x2&line=50x3', [{ productId: 50, quantity: 2 }]],
    ['line=abc&line=51x20', [{ productId: 51, quantity: 20 }]],
  ])('ignores bad lines in %s', (query, lines) => {
    expect(read(query).lines).toEqual(lines);
  });

  it('keeps at most 50 lines', () => {
    const query = Array.from({ length: 60 }, (_, i) => `line=${i + 1}x1`).join('&');
    expect(read(query).lines).toHaveLength(50);
  });

  it('ignores times that are not whole local minutes', () => {
    expect(read('from=2027-03-01T08:00:30&to=2027-02-30T08:00')).toMatchObject({
      from: undefined,
      to: undefined,
    });
  });

  it('writes what is set, a line per product', () => {
    expect(
      writeQuoteInputs({
        branchId: 10,
        from: '2027-03-01T08:00',
        to: '2027-03-02T08:00',
        lines: [
          { productId: 50, quantity: 2 },
          { productId: 51, quantity: 1 },
        ],
      }).toString(),
    ).toBe('branchId=10&from=2027-03-01T08%3A00&to=2027-03-02T08%3A00&line=50x2&line=51x1');
  });

  it('asks for a quote only with a branch, a period that ends after it starts, and a product', () => {
    const inputs = {
      branchId: 10,
      from: '2027-03-01T08:00',
      to: '2027-03-02T08:00',
      lines: [{ productId: 50, quantity: 2 }],
    };
    expect(toQuoteRequest(inputs)).toEqual({
      branchId: 10,
      pickupAt: '2027-03-01T08:00',
      returnAt: '2027-03-02T08:00',
      lines: [{ productId: 50, quantity: 2 }],
    });
    expect(toQuoteRequest({ ...inputs, customerId: 42 })).toMatchObject({ customerId: 42 });
    expect(toQuoteRequest({ ...inputs, branchId: undefined })).toBeUndefined();
    expect(toQuoteRequest({ ...inputs, to: inputs.from })).toBeUndefined();
    expect(toQuoteRequest({ ...inputs, lines: [] })).toBeUndefined();
  });
});

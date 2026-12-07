import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { ProductResponse, QuotePriceList, QuoteRequest, QuoteResponse } from '../../api/model';
import {
  admin,
  auckland,
  aucklandStaff,
  customerSummaryOf,
  harbourBuilders,
  miniExcavator,
  productSummaryOf,
  summaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import { addDays, todayAt } from '../availability/availabilityParams';

const pump: ProductResponse = {
  ...miniExcavator,
  id: 52,
  sku: 'PMS-5',
  name: 'Submersible pump',
  categoryId: 30,
  categoryName: 'Pumps',
};

const nzd = (amount: string) => ({ amount, currency: 'NZD' as const });

const northList: QuotePriceList = {
  id: 3,
  name: 'North 2026',
  regionId: 1,
  validFrom: '2026-01-01',
  customerId: null,
};

/** Two excavators for a day and a pump for a half day, raised to its minimum, with 12.5 % off. */
const quote: QuoteResponse = {
  branchId: auckland.id,
  branchCode: auckland.code,
  branchName: auckland.name,
  pickupAt: '2027-03-01T08:00:00+13:00',
  returnAt: '2027-03-01T11:00:00+13:00',
  customerId: harbourBuilders.id,
  customerCode: harbourBuilders.code,
  customerName: harbourBuilders.name,
  discountPercent: 12.5,
  currency: 'NZD',
  taxRate: 0.15,
  priceList: northList,
  lines: [
    {
      productId: miniExcavator.id,
      sku: miniExcavator.sku,
      productName: miniExcavator.name,
      quantity: 2,
      priceList: northList,
      isHalfDay: false,
      chargeableDays: 1,
      rate: 'Standard',
      units: [{ unit: 'Day', count: 1, rate: nzd('168.00'), amount: nzd('168.00') }],
      rentalCharge: nzd('168.00'),
      minimumCharge: nzd('0.00'),
      minimumChargeApplied: false,
      gross: nzd('336.00'),
      discount: nzd('42.00'),
      net: nzd('294.00'),
    },
    {
      productId: pump.id,
      sku: pump.sku,
      productName: pump.name,
      quantity: 1,
      priceList: northList,
      isHalfDay: true,
      chargeableDays: 0,
      rate: 'Standard',
      units: [{ unit: 'HalfDay', count: 1, rate: nzd('30.00'), amount: nzd('30.00') }],
      rentalCharge: nzd('30.00'),
      minimumCharge: nzd('40.00'),
      minimumChargeApplied: true,
      gross: nzd('40.00'),
      discount: nzd('5.00'),
      net: nzd('35.00'),
    },
  ],
  gross: nzd('376.00'),
  discount: nzd('47.00'),
  subtotal: nzd('329.00'),
  tax: nzd('49.35'),
  total: nzd('378.35'),
};

const quotePath =
  `/quote?branchId=${auckland.id}&customerId=${harbourBuilders.id}` +
  `&from=2027-03-01T08:00&to=2027-03-01T11:00&line=${miniExcavator.id}x2&line=${pump.id}x1`;

/** The pickers' lists and lookups, and POST /api/pricing/quote answering with `answer`. */
function serveQuote(answer: () => Response = () => HttpResponse.json(quote)) {
  const requests: QuoteRequest[] = [];
  server.use(
    http.get('/api/branches', () =>
      HttpResponse.json({ items: [summaryOf(auckland)], page: 1, pageSize: 100, total: 1 }),
    ),
    http.get('/api/products', () =>
      HttpResponse.json({
        items: [productSummaryOf(miniExcavator), productSummaryOf(pump)],
        page: 1,
        pageSize: 20,
        total: 2,
      }),
    ),
    http.get(`/api/products/${miniExcavator.id}`, () => HttpResponse.json(miniExcavator)),
    http.get(`/api/products/${pump.id}`, () => HttpResponse.json(pump)),
    http.get('/api/customers', () =>
      HttpResponse.json({
        items: [customerSummaryOf(harbourBuilders)],
        page: 1,
        pageSize: 20,
        total: 1,
      }),
    ),
    http.get(`/api/customers/${harbourBuilders.id}`, () => HttpResponse.json(harbourBuilders)),
    http.post('/api/pricing/quote', async ({ request }) => {
      requests.push((await request.json()) as QuoteRequest);
      return answer();
    }),
  );
  return requests;
}

describe('quote calculator', () => {
  it('prices what the URL holds and shows the working as the API sent it', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveQuote();

    renderApp(quotePath);

    expect(await screen.findByText('North 2026, from 1 Jan 2026')).toBeInTheDocument();
    expect(requests.at(-1)).toEqual({
      branchId: auckland.id,
      customerId: harbourBuilders.id,
      pickupAt: '2027-03-01T08:00',
      returnAt: '2027-03-01T11:00',
      lines: [
        { productId: miniExcavator.id, quantity: 2 },
        { productId: pump.id, quantity: 1 },
      ],
    });
    expect(screen.getByText('CUS-00042 Harbour Builders Ltd, 12.5% discount')).toBeInTheDocument();
    expect(screen.getByText('1 Mar 2027, 8:00 am (Pacific/Auckland)')).toBeInTheDocument();

    const rowOf = (product: string) => {
      const row = screen.getByRole('cell', { name: product }).closest('tr');
      if (row === null) {
        throw new Error(`No row for ${product}.`);
      }

      return row;
    };
    const excavator = rowOf('EXC-17 Mini excavator');
    const pumpRow = rowOf('PMS-5 Submersible pump');
    expect(
      within(excavator)
        .getAllByRole('cell')
        .map((cell) => cell.textContent),
    ).toEqual([
      'EXC-17 Mini excavator',
      '2',
      'North 2026',
      '1 day',
      '1 × day at 168.00',
      '168.00',
      '0.00',
      '336.00',
      '42.00',
      '294.00',
    ]);
    expect(
      within(pumpRow)
        .getAllByRole('cell')
        .map((cell) => cell.textContent),
    ).toEqual([
      'PMS-5 Submersible pump',
      '1',
      'North 2026',
      'Half day',
      '1 × half day at 30.00',
      '30.00',
      'Applied40.00',
      '40.00',
      '5.00',
      '35.00',
    ]);
    expect(screen.getByText('Tax at 15%')).toBeInTheDocument();
    expect(screen.getByText('NZD 49.35')).toBeInTheDocument();
    expect(screen.getByText('NZD 378.35')).toBeInTheDocument();
  });

  it("names each line's price list and the rate that applied, and why a line from the customer's own list has no discount", async () => {
    const own = {
      id: 9,
      name: 'Harbour 2026',
      regionId: null,
      validFrom: '2026-01-01',
      customerId: harbourBuilders.id,
    };
    const [excavator, pumpLine] = quote.lines;
    server.use(signedInAs(aucklandStaff));
    serveQuote(() =>
      HttpResponse.json({
        ...quote,
        lines: [
          {
            ...excavator!,
            priceList: own,
            chargeableDays: 3,
            rate: 'Weekend',
            units: [{ unit: 'Weekend', count: 1, rate: nzd('300.00'), amount: nzd('300.00') }],
            rentalCharge: nzd('300.00'),
            gross: nzd('600.00'),
            discount: nzd('0.00'),
            net: nzd('600.00'),
          },
          pumpLine!,
        ],
      } satisfies QuoteResponse),
    );

    renderApp(quotePath);

    const link = await screen.findByRole('link', { name: 'Harbour 2026' });
    expect(link).toHaveAttribute('href', '/price-lists/9');
    const row = link.closest('tr');
    if (row === null) {
      throw new Error('No row for the excavator.');
    }

    expect(
      within(row)
        .getAllByRole('cell')
        .map((cell) => cell.textContent),
    ).toEqual([
      'EXC-17 Mini excavator',
      '2',
      'Harbour 2026Own rates',
      '3 days',
      'Weekend rate1 × weekend at 300.00',
      '300.00',
      '0.00',
      '600.00',
      "0.00None on the customer's own rates",
      '600.00',
    ]);
    expect(screen.getByRole('link', { name: 'North 2026' })).toHaveAttribute(
      'href',
      '/price-lists/3',
    );
    expect(screen.getAllByText("None on the customer's own rates")).toHaveLength(1);
  });

  it('keeps the quantities, the products and the customer in the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveQuote();
    const { router, user } = renderApp(quotePath);
    await screen.findByText('NZD 378.35');

    const quantity = screen.getByLabelText('Quantity of line 1');
    await user.clear(quantity);
    await user.type(quantity, '3');
    await waitFor(() =>
      expect(router.state.location.search).toContain(`line=${miniExcavator.id}x3`),
    );
    await waitFor(() =>
      expect(requests.at(-1)?.lines[0]).toEqual({ productId: miniExcavator.id, quantity: 3 }),
    );

    await user.click(screen.getByRole('button', { name: 'Remove line 2' }));
    await waitFor(() => expect(router.state.location.search).not.toContain(`line=${pump.id}x`));

    await user.click(screen.getByRole('combobox', { name: 'Add a product' }));
    await user.click(await screen.findByTitle('PMS-5 Submersible pump'));
    await waitFor(() => expect(router.state.location.search).toContain(`line=${pump.id}x1`));

    // The customer's clear button, which antd shows on hover.
    const clear = screen
      .getByRole('combobox', { name: 'Customer' })
      .closest('.ant-select')
      ?.querySelector('.ant-select-clear');
    if (!clear) {
      throw new Error('The customer picker has no clear button.');
    }

    await user.hover(clear);
    await user.click(clear);
    await waitFor(() => expect(router.state.location.search).not.toContain('customerId'));
    await waitFor(() => expect(requests.at(-1)?.customerId).toBeUndefined());
  });

  it('says why there is no price', async () => {
    server.use(signedInAs(aucklandStaff));
    serveQuote(() =>
      HttpResponse.json(
        {
          status: 422,
          code: 'NO_PRICE',
          title: 'There is no price for this quote.',
          detail: 'North 2026 has no rates for PMS-5.',
        },
        { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
      ),
    );

    renderApp(quotePath);

    expect(await screen.findByText('There is no price for this quote.')).toBeInTheDocument();
    expect(screen.getByText('North 2026 has no rates for PMS-5.')).toBeInTheDocument();
    expect(screen.queryByText('NZD 378.35')).not.toBeInTheDocument();
  });

  it("lists the API's field errors by the input they belong to", async () => {
    server.use(signedInAs(aucklandStaff));
    serveQuote(() =>
      problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
        'lines[1].productId': ['This product is no longer offered.'],
        customerId: ['This customer is inactive.'],
      }),
    );

    renderApp(quotePath);

    expect(await screen.findByText('This quote cannot be priced.')).toBeInTheDocument();
    expect(screen.getByText('Line 2: This product is no longer offered.')).toBeInTheDocument();
    expect(screen.getByText('Customer: This customer is inactive.')).toBeInTheDocument();
  });

  it("starts at the user's branch, tomorrow from 8 am to 5 pm", async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveQuote();
    const tomorrow = addDays(todayAt(auckland.timeZoneId), 1);

    renderApp(`/quote?line=${miniExcavator.id}x1`);

    await waitFor(() =>
      expect(requests.at(-1)).toEqual({
        branchId: auckland.id,
        pickupAt: `${tomorrow}T08:00`,
        returnAt: `${tomorrow}T17:00`,
        lines: [{ productId: miniExcavator.id, quantity: 1 }],
      }),
    );
  });

  it('asks for a branch, a product and a return after the pickup before asking for a price', async () => {
    server.use(signedInAs(admin));
    const requests = serveQuote();
    const { router } = renderApp(`/quote?line=${miniExcavator.id}x1`);
    expect(await screen.findByText('Choose a branch.')).toBeInTheDocument();

    await router.navigate(`/quote?branchId=${auckland.id}`);
    expect(await screen.findByText('Add a product to see its price.')).toBeInTheDocument();

    await router.navigate(
      `/quote?branchId=${auckland.id}&from=2027-03-02T08:00&to=2027-03-01T08:00&line=${miniExcavator.id}x1`,
    );
    expect(await screen.findByText('Return after the pickup.')).toBeInTheDocument();
    expect(requests).toEqual([]);
  });
});

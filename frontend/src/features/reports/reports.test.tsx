import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type {
  ReceivablesReportResponse,
  RepairsReportResponse,
  RevenueReportResponse,
  UtilisationReportResponse,
} from '../../api/model';
import { admin, aucklandStaff, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import { branchList } from '../transfers/transferTestData';

const period = 'from=2027-03-01&to=2027-03-07';

const utilisation: UtilisationReportResponse = {
  from: '2027-03-01',
  to: '2027-03-07',
  totals: { units: 3, availableUnitDays: 21, hiredUnitDays: 3.5, utilisation: 0.1667 },
  rows: {
    items: [
      {
        branchId: 10,
        branchCode: 'AKL01',
        branchName: 'Auckland',
        productId: 1,
        sku: 'EXC-17',
        productName: '1.7 t mini excavator',
        units: 2,
        availableUnitDays: 14,
        hiredUnitDays: 3.5,
        utilisation: 0.25,
      },
      {
        branchId: 10,
        branchCode: 'AKL01',
        branchName: 'Auckland',
        productId: 2,
        sku: 'LDR-10',
        productName: 'Skid steer loader',
        units: 1,
        availableUnitDays: 0,
        hiredUnitDays: 0,
        utilisation: null,
      },
    ],
    page: 1,
    pageSize: 100,
    total: 2,
  },
};

const figures = (revenue: string, invoices = 1) => ({
  invoices,
  hire: revenue,
  charges: '0.00',
  revenue,
  tax: '10.00',
  writtenOff: '0.00',
  debited: '0.00',
  credited: '0.00',
});

const revenue: RevenueReportResponse = {
  from: '2027-03-01',
  to: '2027-03-07',
  currencies: [
    {
      currency: 'NZD',
      totals: figures('640.00', 2),
      months: [{ month: '2027-03', figures: figures('640.00', 2) }],
      branches: [
        {
          branchId: 10,
          branchCode: 'AKL01',
          branchName: 'Auckland',
          figures: figures('640.00', 2),
        },
      ],
      categories: [{ category: 'Excavators', hire: '540.00' }],
      charges: [{ type: 'Cleaning', net: '100.00' }],
      payments: [{ method: 'Cash', taken: '716.00', givenBack: '0.00' }],
    },
    {
      currency: 'AUD',
      totals: figures('200.00'),
      months: [{ month: '2027-03', figures: figures('200.00') }],
      branches: [
        { branchId: 12, branchCode: 'SYD01', branchName: 'Sydney', figures: figures('200.00') },
      ],
      categories: [{ category: 'Not recorded', hire: '200.00' }],
      charges: [],
      payments: [],
    },
  ],
};

const receivables: ReceivablesReportResponse = {
  today: '2027-03-11',
  refundTotals: [{ currency: 'NZD', orders: 1, amount: '115.00' }],
  refundsDue: [
    {
      orderId: 78,
      orderNumber: 'AKL-000078',
      status: 'Closed',
      kind: 'RefundDue',
      customerId: 5,
      customerCode: 'C-0005',
      customerName: 'Totara Earthworks',
      branchId: 10,
      branchCode: 'AKL01',
      branchName: 'Auckland',
      currency: 'NZD',
      since: '2027-03-09',
      ageDays: 2,
      bucket: 'Days0To7',
      balance: '115.00',
    },
  ],
  totals: [
    {
      currency: 'NZD',
      orders: 1,
      balance: '621.00',
      buckets: [
        { bucket: 'Days0To7', orders: 0, balance: '0.00' },
        { bucket: 'Days8To30', orders: 1, balance: '621.00' },
        { bucket: 'Days31To60', orders: 0, balance: '0.00' },
        { bucket: 'Over60', orders: 0, balance: '0.00' },
      ],
    },
  ],
  rows: {
    items: [
      {
        orderId: 77,
        orderNumber: 'AKL-000077',
        status: 'Returned',
        kind: 'Owing',
        customerId: 5,
        customerCode: 'C-0005',
        customerName: 'Totara Earthworks',
        branchId: 10,
        branchCode: 'AKL01',
        branchName: 'Auckland',
        currency: 'NZD',
        since: '2027-03-01',
        ageDays: 10,
        bucket: 'Days8To30',
        balance: '621.00',
      },
    ],
    page: 1,
    pageSize: 100,
    total: 1,
  },
};

const repairs: RepairsReportResponse = {
  from: '2027-03-01',
  to: '2027-03-07',
  openRepairs: 2,
  totals: [
    {
      currency: 'NZD',
      figures: {
        repairs: 3,
        retired: 1,
        daysOut: 9,
        cost: '450.00',
        charged: '300.00',
        notRecovered: '200.00',
      },
    },
  ],
  rows: {
    items: [
      {
        branchId: 10,
        branchCode: 'AKL01',
        branchName: 'Auckland',
        productId: 1,
        sku: 'EXC-17',
        productName: '1.7 t mini excavator',
        currency: 'NZD',
        figures: {
          repairs: 3,
          retired: 1,
          daysOut: 9,
          cost: '450.00',
          charged: '300.00',
          notRecovered: '200.00',
        },
      },
    ],
    page: 1,
    pageSize: 100,
    total: 1,
  },
};

function serve() {
  const requests: URL[] = [];
  server.use(
    http.get('/api/branches', () => HttpResponse.json(branchList)),
    http.get('/api/reports/utilisation', ({ request }) => {
      requests.push(new URL(request.url));
      return HttpResponse.json(utilisation);
    }),
    http.get('/api/reports/repairs', ({ request }) => {
      requests.push(new URL(request.url));
      return HttpResponse.json(repairs);
    }),
    http.get('/api/reports/revenue', ({ request }) => {
      requests.push(new URL(request.url));
      return HttpResponse.json(revenue);
    }),
    http.get('/api/reports/receivables', ({ request }) => {
      requests.push(new URL(request.url));
      return HttpResponse.json(receivables);
    }),
  );
  return requests;
}

afterEach(() => vi.restoreAllMocks());

describe('reports', () => {
  it('shows utilisation with its totals, a bar for each row, and a note for a unit that was never available', async () => {
    server.use(signedInAs(northManager));
    const requests = serve();
    renderApp(`/reports/utilisation?${period}&branchId=10`);

    const row = (await screen.findByText('EXC-17 1.7 t mini excavator')).closest(
      'tr',
    ) as HTMLElement;
    expect(within(row).getByText('14.00')).toBeInTheDocument();
    expect(within(row).getByRole('img', { name: 'EXC-17 utilisation 25%' })).toBeInTheDocument();
    expect(within(row).getAllByText('25%').length).toBeGreaterThan(0);
    expect(screen.getByText('Not available')).toBeInTheDocument();
    expect(screen.getByText('16.67%')).toBeInTheDocument();
    expect(requests.at(-1)?.searchParams.toString()).toBe(
      'branchId=10&from=2027-03-01&to=2027-03-07&page=1&pageSize=100',
    );
  });

  it('keeps the branch in the address and asks again when it changes', async () => {
    server.use(signedInAs(northManager));
    const requests = serve();
    const { router, user } = renderApp(`/reports/utilisation?${period}`);
    await screen.findByText('EXC-17 1.7 t mini excavator');

    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));

    await waitFor(() => expect(router.state.location.search).toBe(`?branchId=10&${period}`));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('branchId')).toBe('10'));
  });

  it('refuses a period over a year without asking the API', async () => {
    server.use(signedInAs(admin));
    const requests = serve();
    renderApp('/reports/utilisation?from=2027-01-01&to=2028-01-02');

    expect(await screen.findByText('A report covers at most 366 days.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Download CSV/ })).toBeDisabled();
    expect(requests).toHaveLength(0);
  });

  it('shows revenue in a block for each currency, with the tax beside it', async () => {
    server.use(signedInAs(admin));
    serve();
    renderApp(`/reports/revenue?${period}`);

    const nzd = within(await screen.findByRole('region', { name: 'NZD revenue' }));
    expect(nzd.getAllByText('NZD 640.00').length).toBeGreaterThan(0);
    expect(nzd.getByText('NZD 540.00')).toBeInTheDocument();
    expect(nzd.getByText('Cleaning')).toBeInTheDocument();
    expect(nzd.getByText('NZD 716.00')).toBeInTheDocument();
    const aud = within(screen.getByRole('region', { name: 'AUD revenue' }));
    expect(aud.getAllByText('AUD 200.00').length).toBeGreaterThan(0);
    expect(aud.getByText('Not recorded')).toBeInTheDocument();
    expect(nzd.getAllByText('Mar 2027').length).toBeGreaterThan(0);
  });

  it('says so when nothing was invoiced', async () => {
    server.use(signedInAs(admin));
    server.use(
      http.get('/api/branches', () => HttpResponse.json(branchList)),
      http.get('/api/reports/revenue', () =>
        HttpResponse.json({
          from: '2027-03-01',
          to: '2027-03-07',
          currencies: [
            {
              ...revenue.currencies[0],
              totals: figures('0.00', 0),
              months: [],
              branches: [],
              categories: [],
              charges: [],
              payments: [],
            },
          ],
        }),
      ),
    );
    renderApp(`/reports/revenue?${period}`);

    expect(await screen.findByText('Nothing was invoiced in this period.')).toBeInTheDocument();
  });

  it('lists receivables with each order linking to its page, the age and the totals by age', async () => {
    server.use(signedInAs(northManager));
    serve();
    renderApp('/reports/receivables');

    const link = await screen.findByRole('link', { name: 'AKL-000077' });
    expect(link).toHaveAttribute('href', '/orders/77');
    const row = within(link.closest('tr') as HTMLElement);
    expect(row.getByText('Owing')).toBeInTheDocument();
    expect(row.getByText('10 days')).toBeInTheDocument();
    expect(row.getByText('NZD 621.00')).toBeInTheDocument();
    expect(screen.getByText(/NZD: NZD 621.00 owed on 1 order/)).toBeInTheDocument();
    expect(screen.getByText('8 to 30 days')).toBeInTheDocument();
    const due = screen.getByRole('region', { name: 'Refunds due' });
    expect(within(due).getByText('NZD 115.00 to be given back on 1 order')).toBeInTheDocument();
    expect(within(due).getByRole('link', { name: 'AKL-000078' })).toBeInTheDocument();
  });

  it('shows the repairs closed in the period with what they cost and what customers were charged, and how many are still open', async () => {
    server.use(signedInAs(northManager));
    const requests = serve();
    renderApp(`/reports/repairs?${period}&branchId=10`);

    const row = (await screen.findByRole('row', { name: /EXC-17/ })) as HTMLElement;
    expect(within(row).getByText('NZD 450.00')).toBeInTheDocument();
    expect(within(row).getByText('NZD 300.00')).toBeInTheDocument();
    expect(within(row).getByText('NZD 200.00')).toBeInTheDocument();
    expect(screen.getByText(/2 repairs are still open and not counted/)).toBeInTheDocument();
    expect(screen.getByText('Charged to customers')).toBeInTheDocument();
    expect(requests[0]?.searchParams.get('branchId')).toBe('10');
  });

  it('downloads the CSV with the same branch and period as the screen', async () => {
    server.use(signedInAs(northManager));
    serve();
    const seen: { url: URL; accept: string | null }[] = [];
    server.use(
      http.get('/api/reports/utilisation', ({ request }) => {
        if (request.headers.get('Accept') === 'text/csv') {
          seen.push({ url: new URL(request.url), accept: request.headers.get('Accept') });
          return new HttpResponse('Branch code\r\n', {
            headers: {
              'Content-Type': 'text/csv; charset=utf-8',
              'Content-Disposition':
                'attachment; filename="utilisation-2027-03-01-to-2027-03-07.csv"',
            },
          });
        }
        return HttpResponse.json(utilisation);
      }),
    );
    const createObjectURL = vi.fn(() => 'blob:report');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() }));
    const click = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);
    const { user } = renderApp(`/reports/utilisation?${period}&branchId=10`);

    await user.click(await screen.findByRole('button', { name: /Download CSV/ }));

    await waitFor(() => expect(click).toHaveBeenCalled());
    expect(seen[0]?.url.searchParams.toString()).toBe('branchId=10&from=2027-03-01&to=2027-03-07');
    expect(createObjectURL).toHaveBeenCalled();
  });

  it('offers the Reports area to managers and admins, not to staff, who are told when they open the address', async () => {
    server.use(signedInAs(aucklandStaff));
    serve();
    const first = renderApp('/reports/revenue');

    expect(
      await screen.findByText('Reports are for region managers and admins.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: /Reports/ })).not.toBeInTheDocument();
    first.queryClient.clear();
  });

  it('puts Reports in the menu for a region manager', async () => {
    server.use(signedInAs(northManager));
    serve();
    renderApp('/reports/receivables');

    expect(await screen.findByRole('menuitem', { name: /Reports/ })).toBeInTheDocument();
  });
});

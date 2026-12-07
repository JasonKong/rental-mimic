import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { OrderSummary } from '../../api/model';
import {
  anaLee,
  auckland,
  aucklandStaff,
  customerSummaryOf,
  hamilton,
  harbourBuilders,
  summaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import { orderSummaryOf, quoteOrder, reservedOrder } from './orderTestData';

const reserved = orderSummaryOf(reservedOrder);
const quote: OrderSummary = { ...orderSummaryOf(quoteOrder), id: 501, number: 'AKL01-000124' };
const overdue: OrderSummary = {
  ...reserved,
  id: 502,
  number: 'AKL01-000125',
  status: 'OnRent',
  returnAt: '2020-01-31T17:00:00+13:00',
};

/**
 * GET /api/orders answers with `items` and a `total` larger than one page, and records the query
 * string of every request; branches and customers answer for the filters' selects.
 */
function serveOrders(items: OrderSummary[] = [reserved, quote], total = 48) {
  const requests: URLSearchParams[] = [];
  server.use(
    signedInAs(aucklandStaff),
    http.get('/api/orders', ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.push(params);
      return HttpResponse.json({
        items,
        page: Number(params.get('page')),
        pageSize: Number(params.get('pageSize')),
        total,
      });
    }),
    http.get('/api/branches', () =>
      HttpResponse.json({
        items: [summaryOf(auckland), hamilton],
        page: 1,
        pageSize: 100,
        total: 2,
      }),
    ),
    http.get('/api/customers', () =>
      HttpResponse.json({
        items: [customerSummaryOf(harbourBuilders), anaLee],
        page: 1,
        pageSize: 20,
        total: 2,
      }),
    ),
    http.get(`/api/customers/${harbourBuilders.id}`, () => HttpResponse.json(harbourBuilders)),
    http.get(`/api/branches/${auckland.id}`, () => HttpResponse.json(auckland)),
  );
  return requests;
}

const lastQuery = (requests: URLSearchParams[]) => Object.fromEntries(requests.at(-1) ?? []);

describe('order list', () => {
  it('asks for the search, filters and page in the URL', async () => {
    const requests = serveOrders();

    renderApp(
      '/orders?q=akl&branchId=10&status=Reserved&customerId=42&from=2027-03-01&to=2027-03-31&page=2',
    );

    expect(await screen.findByRole('link', { name: 'AKL01-000123' })).toHaveAttribute(
      'href',
      `/orders/${reservedOrder.id}`,
    );
    expect(lastQuery(requests)).toEqual({
      q: 'akl',
      branchId: '10',
      status: 'Reserved',
      customerId: '42',
      from: '2027-03-01',
      to: '2027-03-31',
      page: '2',
      pageSize: '20',
    });
    expect(screen.getByLabelText('Search orders')).toHaveValue('akl');
    expect(screen.getByLabelText('Pickup from')).toHaveValue('2027-03-01');
    expect(screen.getByLabelText('Pickup to')).toHaveValue('2027-03-31');
    expect(
      await screen.findByText('CUS-00042 Harbour Builders Ltd (12.5% off)'),
    ).toBeInTheDocument();
    expect(screen.getByText('Reserved', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByText('Quote', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getAllByRole('cell', { name: 'Tue 2 Mar 2027, 8:00 am' })).toHaveLength(2);
    expect(screen.getAllByRole('cell', { name: 'NZD 1014.30' })).toHaveLength(2);
    expect(screen.getByText('48 orders')).toBeInTheDocument();
  });

  it('puts a search in the URL and starts at page 1', async () => {
    const requests = serveOrders();
    const { router, user } = renderApp('/orders?page=3');
    await screen.findByRole('link', { name: 'AKL01-000123' });

    await user.type(screen.getByLabelText('Search orders'), 'harbour{Enter}');

    await waitFor(() => expect(router.state.location.search).toBe('?q=harbour'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({ q: 'harbour', page: '1', pageSize: '20' }),
    );
  });

  it('filters by branch, status and customer through the URL', async () => {
    const requests = serveOrders();
    const { router, user } = renderApp('/orders?page=2');
    await screen.findByRole('link', { name: 'AKL01-000123' });

    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));
    await waitFor(() => expect(router.state.location.search).toBe('?branchId=10'));

    await user.click(screen.getByRole('combobox', { name: 'Status' }));
    await user.click(await screen.findByTitle('On rent'));
    await waitFor(() => expect(router.state.location.search).toBe('?branchId=10&status=OnRent'));

    await user.click(screen.getByRole('combobox', { name: 'Customer' }));
    await user.click(await screen.findByTitle('CUS-00042 Harbour Builders Ltd (12.5% off)'));
    await waitFor(() =>
      expect(router.state.location.search).toBe('?branchId=10&status=OnRent&customerId=42'),
    );
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({
        branchId: '10',
        status: 'OnRent',
        customerId: '42',
        page: '1',
        pageSize: '20',
      }),
    );
  });

  it('filters by pickup dates through the URL, and an emptied date stops filtering', async () => {
    const requests = serveOrders();
    const { router } = renderApp('/orders?to=2027-03-31&page=2');
    await screen.findByRole('link', { name: 'AKL01-000123' });

    fireEvent.change(screen.getByLabelText('Pickup from'), { target: { value: '2027-03-01' } });
    await waitFor(() =>
      expect(router.state.location.search).toBe('?from=2027-03-01&to=2027-03-31'),
    );

    fireEvent.change(screen.getByLabelText('Pickup to'), { target: { value: '' } });
    await waitFor(() => expect(router.state.location.search).toBe('?from=2027-03-01'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({ from: '2027-03-01', page: '1', pageSize: '20' }),
    );
  });

  it('keeps the page in the URL', async () => {
    const requests = serveOrders();
    const { router, user } = renderApp('/orders?status=Quote');
    await screen.findByRole('link', { name: 'AKL01-000123' });

    await user.click(screen.getByRole('button', { name: 'Page 3' }));

    await waitFor(() => expect(router.state.location.search).toBe('?status=Quote&page=3'));
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ status: 'Quote', page: '3' }));
  });

  it('filters by where the order was placed, and tags the orders placed online', async () => {
    const requests = serveOrders([{ ...reserved, source: 'Online' }, quote], 2);
    const { router, user } = renderApp('/orders');
    const online = (await screen.findByRole('link', { name: 'AKL01-000123' })).closest('tr')!;
    expect(within(online).getByText('Online', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getAllByText('Online', { selector: '.ant-tag' })).toHaveLength(1);

    await user.click(screen.getByRole('combobox', { name: 'Placed' }));
    await user.click(await screen.findByTitle('Online'));

    await waitFor(() => expect(router.state.location.search).toBe('?source=Online'));
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ source: 'Online' }));
  });

  it('marks an order on rent after its return time as overdue', async () => {
    serveOrders([reserved, overdue], 2);

    renderApp('/orders');

    expect(await screen.findByText('Overdue', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getAllByText('Overdue')).toHaveLength(1);
    expect(screen.getByText('2 orders')).toBeInTheDocument();
  });

  it('is in the navigation, and says when nothing matches', async () => {
    serveOrders([], 0);
    const { router, user } = renderApp('/');

    await user.click(await screen.findByRole('menuitem', { name: /Orders/ }));

    expect(router.state.location.pathname).toBe('/orders');
    expect(await screen.findByText('No orders match.')).toBeInTheDocument();
  });
});

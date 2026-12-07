import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { MeResponse } from '../../api/model';
import { aucklandStaff, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import {
  branchList,
  inTransitTransfer,
  requestedTransfer,
  summaryOfTransfer,
} from './transferTestData';

function serveList(me: MeResponse = northManager) {
  const requests: URLSearchParams[] = [];
  server.use(
    signedInAs(me),
    http.get('/api/branches', () => HttpResponse.json(branchList)),
    http.get('/api/transfers', ({ request }) => {
      requests.push(new URL(request.url).searchParams);
      return HttpResponse.json({
        items: [
          summaryOfTransfer({ ...inTransitTransfer, id: 701, number: 'TRF-00013' }),
          summaryOfTransfer(requestedTransfer),
        ],
        page: 1,
        pageSize: 20,
        total: 2,
      });
    }),
  );
  return requests;
}

describe('transfer list', () => {
  it('lists transfers with their status, branches, times and units, each linking to its page', async () => {
    serveList();
    renderApp('/transfers');

    const link = await screen.findByRole('link', { name: 'TRF-00012' });
    expect(link).toHaveAttribute('href', '/transfers/700');
    const row = within(link.closest('tr') as HTMLElement);
    expect(row.getByText('Requested')).toBeInTheDocument();
    expect(row.getByText('AKL01')).toBeInTheDocument();
    expect(row.getByText('HLZ01')).toBeInTheDocument();
    expect(row.getByText('Tue 2 Mar 2027, 9:00 am')).toBeInTheDocument();
    expect(row.getByText('Wed 3 Mar 2027, 12:00 pm')).toBeInTheDocument();
    expect(screen.getByText('In transit')).toBeInTheDocument();
    expect(screen.getByText('2 transfers')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /New transfer/ })).toHaveAttribute(
      'href',
      '/transfers/new',
    );
  });

  it('keeps the branch, direction and status in the URL and asks for them', async () => {
    const requests = serveList();
    const { router, user } = renderApp('/transfers');
    await screen.findByRole('link', { name: 'TRF-00012' });
    expect(screen.getByRole('combobox', { name: 'Direction' })).toBeDisabled();

    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));
    await user.click(screen.getByRole('combobox', { name: 'Direction' }));
    await user.click(await screen.findByTitle('Coming to the branch'));
    await user.click(screen.getByRole('combobox', { name: 'Status' }));
    await user.click(await screen.findByTitle('In transit'));

    await waitFor(() =>
      expect(router.state.location.search).toBe('?branchId=10&direction=In&status=InTransit'),
    );
    await waitFor(() =>
      expect(requests.at(-1)?.toString()).toBe(
        'branchId=10&direction=In&status=InTransit&page=1&pageSize=20',
      ),
    );
  });

  it('offers a new transfer only to those who plan them', async () => {
    serveList(aucklandStaff);
    renderApp('/transfers');

    await screen.findByRole('link', { name: 'TRF-00012' });
    expect(screen.queryByRole('link', { name: /New transfer/ })).not.toBeInTheDocument();
  });
});

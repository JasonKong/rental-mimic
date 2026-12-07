import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { CreateTransferRequest, MeResponse } from '../../api/model';
import {
  auckland,
  aucklandStaff,
  hamilton,
  miniExcavator,
  northManager,
  productSummaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import { branchList, candidates, requestedTransfer } from './transferTestData';

/** What the form reads, and the transfer it creates; `answer` replaces the 201. */
function serveForm(me: MeResponse = northManager, answer?: () => Response) {
  const sent: {
    body?: CreateTransferRequest;
    key?: string | null;
    candidates: URLSearchParams[];
  } = { candidates: [] };
  server.use(
    signedInAs(me),
    http.get('/api/branches', () => HttpResponse.json(branchList)),
    http.get('/api/branches/:id/calendar', ({ request }) => {
      const date = new URL(request.url).searchParams.get('from');
      return HttpResponse.json([
        { date, isOpen: true, opensAt: '07:30:00', closesAt: '17:00:00', closureReason: null },
      ]);
    }),
    http.get('/api/products', () =>
      HttpResponse.json({
        items: [productSummaryOf(miniExcavator)],
        page: 1,
        pageSize: 20,
        total: 1,
      }),
    ),
    http.get(`/api/products/${miniExcavator.id}`, () => HttpResponse.json(miniExcavator)),
    http.get('/api/transfers/candidates', ({ request }) => {
      sent.candidates.push(new URL(request.url).searchParams);
      return HttpResponse.json(candidates);
    }),
    http.post('/api/transfers', async ({ request }) => {
      sent.body = (await request.json()) as CreateTransferRequest;
      sent.key = request.headers.get('Idempotency-Key');
      return answer ? answer() : HttpResponse.json(requestedTransfer, { status: 201 });
    }),
    http.get(`/api/transfers/${requestedTransfer.id}`, () => HttpResponse.json(requestedTransfer)),
  );
  return sent;
}

type User = ReturnType<typeof renderApp>['user'];

/** Auckland to Hamilton, Tuesday 9 am to Wednesday noon, with EXC-0001 ticked. */
async function fillTransfer(user: User) {
  await user.click(await screen.findByRole('combobox', { name: 'From' }));
  await user.click(await screen.findByTitle('AKL01 Auckland'));
  await user.click(screen.getByRole('combobox', { name: 'To' }));
  // The From list stays in the page, closed, with Hamilton in it too.
  await waitFor(() => expect(screen.getAllByTitle('HLZ01 Hamilton')).toHaveLength(2));
  await user.click(screen.getAllByTitle('HLZ01 Hamilton').at(-1) as HTMLElement);
  fireEvent.change(screen.getByLabelText('Dispatch'), { target: { value: '2027-03-02T09:00' } });
  fireEvent.change(screen.getByLabelText('Arrival'), { target: { value: '2027-03-03T12:00' } });
  await user.click(screen.getByRole('combobox', { name: 'Product' }));
  await user.click(await screen.findByTitle('EXC-17 Mini excavator'));
  await user.click(await screen.findByRole('checkbox', { name: 'Send EXC-0001' }));
}

const request = () => screen.getByRole('button', { name: 'Request transfer' });

describe('new transfer', () => {
  it('offers the branches the user manages, the hours on each day and the units that can go', async () => {
    const sent = serveForm();
    const { user } = renderApp('/transfers/new');

    await user.click(await screen.findByRole('combobox', { name: 'From' }));
    expect(await screen.findByTitle('AKL01 Auckland')).toBeInTheDocument();
    expect(screen.queryByTitle('SYD01 Sydney')).not.toBeInTheDocument();
    await user.click(screen.getByTitle('AKL01 Auckland'));
    expect(request()).toBeDisabled();
    expect(screen.getByText('Choose the branch they go to.')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Dispatch'), { target: { value: '2027-03-02T09:00' } });
    expect(await screen.findByText('Tue 2 Mar: open 7:30 am to 5:00 pm')).toBeInTheDocument();
    await user.click(screen.getByRole('combobox', { name: 'Product' }));
    await user.click(await screen.findByTitle('EXC-17 Mini excavator'));

    expect(await screen.findByRole('checkbox', { name: 'Send EXC-0001' })).toBeEnabled();
    expect(screen.getByRole('checkbox', { name: 'Send EXC-0002' })).toBeDisabled();
    expect(
      screen.getByText('Order from Tue 2 Mar 2027, 8:00 am to Thu 4 Mar 2027, 6:30 pm'),
    ).toBeInTheDocument();
    expect(sent.candidates.at(-1)?.toString()).toBe(
      `branchId=${auckland.id}&productId=${miniExcavator.id}&dispatchAt=2027-03-02T09%3A00`,
    );
  });

  it('requests the transfer with a key and opens it', async () => {
    const sent = serveForm();
    const { router, user } = renderApp('/transfers/new');

    await fillTransfer(user);
    expect(
      within(screen.getByRole('region', { name: 'Units' })).getByText('EXC-0001', {
        selector: '.ant-tag',
      }),
    ).toBeInTheDocument();
    await user.type(screen.getByLabelText('Note (optional)'), ' For the Hamilton job ');
    await user.click(request());

    expect(await screen.findByRole('heading', { name: 'Transfer TRF-00012' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/transfers/700');
    expect(sent.body).toEqual({
      fromBranchId: auckland.id,
      toBranchId: hamilton.id,
      dispatchAt: '2027-03-02T09:00',
      arriveAt: '2027-03-03T12:00',
      assetIds: [70],
      note: 'For the Hamilton job',
    });
    expect(sent.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(screen.getByText('Transfer TRF-00012 requested.')).toBeInTheDocument();
  });

  it('names the unit the API refused, and says why a request was turned down', async () => {
    serveForm(northManager, () =>
      problem(400, 'VALIDATION_FAILED', 'Some values are not valid.', {
        'assetIds[0]': ['EXC-0001 is retired.'],
        arriveAt: ['Arrive after the dispatch.'],
      }),
    );
    const { user } = renderApp('/transfers/new');

    await fillTransfer(user);
    await user.click(request());

    expect(await screen.findByText('The transfer was not requested.')).toBeInTheDocument();
    expect(screen.getByText('Unit EXC-0001: EXC-0001 is retired.')).toBeInTheDocument();
    expect(screen.getByText('Arrival: Arrive after the dispatch.')).toBeInTheDocument();
  });

  it('shows the detail of a conflict', async () => {
    serveForm(northManager, () =>
      problem(
        409,
        'CONFLICT',
        'Units are booked after the dispatch.',
        undefined,
        'EXC-0001 is booked after the dispatch.',
      ),
    );
    const { user } = renderApp('/transfers/new');

    await fillTransfer(user);
    await user.click(request());

    expect(await screen.findByText('Units are booked after the dispatch.')).toBeInTheDocument();
    expect(screen.getByText('EXC-0001 is booked after the dispatch.')).toBeInTheDocument();
  });

  it('tells staff who plans transfers', async () => {
    serveForm(aucklandStaff);
    renderApp('/transfers/new');

    expect(
      await screen.findByText(
        'Region managers and admins plan transfers. Staff dispatch and receive them.',
      ),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.queryByRole('combobox', { name: 'From' })).not.toBeInTheDocument(),
    );
  });
});

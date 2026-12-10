import { act, screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { BranchBoard } from '../../api/model';
import { admin, auckland, aucklandStaff, hamilton, summaryOf } from '../../test/fixtures';
import { boardHub } from '../../test/boardHub';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import type { MeResponse } from '../../api/model';
import { boardRefreshMs } from './boardFormat';
import { aucklandBoard, emptyBoard } from './boardTestData';

/** Monday 1 March 2027, 10 pm in Auckland. */
const mondayNight = new Date('2027-03-01T09:00:00Z');

let dueUnits: unknown[] = [];
let openRepairs = 0;

/** The branches and the board; the board answers for the branch and the date it is asked for. */
function serveBoard(board: BranchBoard = aucklandBoard, me: MeResponse = aucklandStaff) {
  dueUnits = [];
  openRepairs = 0;
  const requests: URL[] = [];
  server.use(
    signedInAs(me),
    http.get('/api/branches', () =>
      HttpResponse.json({
        items: [summaryOf(auckland), hamilton],
        page: 1,
        pageSize: 100,
        total: 2,
      }),
    ),
    http.get('/api/branches/:id/service-due', () => HttpResponse.json(dueUnits)),
    http.get('/api/branches/:id/repairs', () =>
      HttpResponse.json({ items: [], page: 1, pageSize: 1, total: openRepairs }),
    ),
    http.get('/api/branches/:id/board', ({ request, params }) => {
      const url = new URL(request.url);
      requests.push(url);
      const branch =
        params.id === String(hamilton.id)
          ? {
              id: hamilton.id,
              code: hamilton.code,
              name: hamilton.name,
              timeZoneId: hamilton.timeZoneId,
            }
          : board.branch;
      return HttpResponse.json({
        ...board,
        branch,
        date: url.searchParams.get('date') ?? board.date,
      });
    }),
  );
  return requests;
}

const section = (name: string) => within(screen.getByRole('region', { name }));

describe('branch board', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'], now: mondayNight });
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it("shows today at the user's branch, each row linking to its order", async () => {
    const requests = serveBoard();
    renderApp('/board');

    expect(await screen.findByText('AKL01 Auckland, Mon 1 Mar (today)')).toBeInTheDocument();
    expect(requests[0]?.pathname).toBe(`/api/branches/${auckland.id}/board`);
    expect(requests[0]?.search).toBe('');
    expect(
      screen.getByText('As of Mon 1 Mar 2027, 10:00 pm at the branch. Refreshes every minute.'),
    ).toBeInTheDocument();

    const pickups = section('Pickups');
    expect(pickups.getByRole('heading', { name: 'Pickups (1)' })).toBeInTheDocument();
    expect(pickups.getByRole('link', { name: 'AKL01-000124' })).toHaveAttribute(
      'href',
      '/orders/501',
    );
    expect(pickups.getByText('8:30 am')).toBeInTheDocument();
    expect(pickups.getByRole('link', { name: 'CUS-00042 Harbour Builders Ltd' })).toHaveAttribute(
      'href',
      '/customers/42',
    );
    expect(pickups.getByText('EXC-0003')).toBeInTheDocument();
    expect(pickups.getByText('Wed 3 Mar 2027, 4:00 pm')).toBeInTheDocument();
    expect(pickups.getByText('NZD 621.00')).toBeInTheDocument();

    const returns = section('Returns');
    expect(returns.getByRole('link', { name: 'AKL01-000125' })).toHaveAttribute(
      'href',
      '/orders/502',
    );
    expect(returns.getByText('11:00 pm')).toBeInTheDocument();
    expect(returns.getByText('SCL-0001, SCL-0002')).toBeInTheDocument();

    const overdue = section('Overdue');
    expect(overdue.getByRole('link', { name: 'AKL01-000126' })).toHaveAttribute(
      'href',
      '/orders/503',
    );
    expect(overdue.getByText('Sun 28 Feb 2027, 4:00 pm')).toBeInTheDocument();

    const conflicts = section('Conflicts');
    const [late, outOfService] = conflicts.getAllByRole('row').slice(1);
    const lateRow = within(late as HTMLElement);
    expect(lateRow.getByRole('link', { name: 'EXC-0001' })).toHaveAttribute('href', '/assets/70');
    expect(lateRow.getByText('Overdue and booked again')).toBeInTheDocument();
    expect(lateRow.getByRole('link', { name: 'AKL01-000126' })).toHaveAttribute(
      'href',
      '/orders/503',
    );
    expect(
      lateRow.getByRole('cell', { name: 'AKL01-000128 from Tue 2 Mar 2027, 8:30 am' }),
    ).toBeInTheDocument();
    expect(lateRow.getByRole('link', { name: 'AKL01-000128' })).toHaveAttribute(
      'href',
      '/orders/505',
    );
    const brokenRow = within(outOfService as HTMLElement);
    expect(brokenRow.getByRole('link', { name: 'EXC-0003' })).toHaveAttribute('href', '/assets/72');
    expect(brokenRow.getByText('Under repair')).toBeInTheDocument();
    expect(brokenRow.getByText('Out of service')).toBeInTheDocument();
    expect(brokenRow.getByRole('cell', { name: '—' })).toBeInTheDocument();

    const quotes = section('Expiring quotes');
    expect(quotes.getByRole('link', { name: 'AKL01-000127' })).toHaveAttribute(
      'href',
      '/orders/504',
    );
    expect(quotes.getByText('3 Mar 2027')).toBeInTheDocument();
    expect(quotes.getByText('Mon 8 Mar 2027, 8:30 am')).toBeInTheDocument();
  });

  it('counts the units due for service and links to the list', async () => {
    serveBoard();
    dueUnits = [
      { assetId: 1, assetTag: 'EXC-0001' },
      { assetId: 2, assetTag: 'EXC-0002' },
    ];
    renderApp('/board');

    const link = await within(
      await screen.findByRole('region', { name: 'Service due' }),
    ).findByRole('link', { name: '2 units are due for service' });
    expect(link).toHaveAttribute('href', `/branches/${auckland.id}?tab=service`);
    expect(screen.getByRole('heading', { name: 'Service due (2)' })).toBeInTheDocument();
  });

  it('counts the units under repair and links to the repairs', async () => {
    serveBoard();
    openRepairs = 3;
    renderApp('/board');

    const link = await within(await screen.findByRole('region', { name: 'Repairs' })).findByRole(
      'link',
      { name: '3 units are under repair' },
    );
    expect(link).toHaveAttribute('href', `/branches/${auckland.id}?tab=repairs`);
    expect(screen.getByRole('heading', { name: 'Repairs (3)' })).toBeInTheDocument();
  });

  it('lists the transfers to dispatch and those on their way, each linking to its transfer', async () => {
    serveBoard();
    renderApp('/board');
    await screen.findByText('AKL01 Auckland, Mon 1 Mar (today)');

    const outgoing = section('Transfers to dispatch');
    expect(
      outgoing.getByRole('heading', { name: 'Transfers to dispatch (1)' }),
    ).toBeInTheDocument();
    expect(outgoing.getByRole('link', { name: 'TRF-00012' })).toHaveAttribute(
      'href',
      '/transfers/601',
    );
    expect(outgoing.getByText('Mon 1 Mar 2027, 9:00 am')).toBeInTheDocument();
    expect(outgoing.getByRole('columnheader', { name: 'To' })).toBeInTheDocument();
    expect(outgoing.getByText('HLZ01 Hamilton')).toBeInTheDocument();
    expect(outgoing.getByText('EXC-0004, EXC-0005')).toBeInTheDocument();

    const incoming = section('Transfers in transit');
    expect(incoming.getByRole('link', { name: 'TRF-00013' })).toHaveAttribute(
      'href',
      '/transfers/602',
    );
    expect(incoming.getByRole('columnheader', { name: 'Due' })).toBeInTheDocument();
    expect(incoming.getByText('Tue 2 Mar 2027, 10:00 am')).toBeInTheDocument();
    expect(incoming.getByText('HLZ01 Hamilton')).toBeInTheDocument();
  });

  it('tags the orders placed online', async () => {
    serveBoard({
      ...aucklandBoard,
      pickups: aucklandBoard.pickups.map((order) => ({ ...order, source: 'Online' as const })),
    });
    renderApp('/board');

    const pickups = await waitFor(() => section('Pickups'));
    expect(await pickups.findByText('Online', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(section('Returns').queryByText('Online', { selector: '.ant-tag' })).toBeNull();
  });

  it('says when a section has nothing in it', async () => {
    serveBoard(emptyBoard);
    renderApp('/board');

    expect(await screen.findByText('No pickups on this day.')).toBeInTheDocument();
    expect(screen.getByText('No returns due on this day.')).toBeInTheDocument();
    expect(screen.getByText('Nothing is overdue.')).toBeInTheDocument();
    expect(screen.getByText('No conflicts.')).toBeInTheDocument();
    expect(screen.getByText('No quotes expire in these three days.')).toBeInTheDocument();
    expect(screen.getByText('No transfers to dispatch.')).toBeInTheDocument();
    expect(screen.getByText('Nothing is on its way.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Conflicts (0)' })).toBeInTheDocument();
  });

  it('keeps the branch and the date in the URL', async () => {
    const requests = serveBoard(aucklandBoard, admin);
    const { router, user } = renderApp('/board');
    expect(await screen.findByText('AKL01 Auckland, Mon 1 Mar (today)')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Today' })).toBeDisabled();

    await user.click(screen.getByRole('button', { name: 'Day after' }));

    await waitFor(() =>
      expect(router.state.location.search).toBe(`?branchId=${auckland.id}&date=2027-03-02`),
    );
    expect(await screen.findByText('AKL01 Auckland, Tue 2 Mar')).toBeInTheDocument();
    expect(requests.at(-1)?.searchParams.get('date')).toBe('2027-03-02');
    expect(screen.getByLabelText('Date')).toHaveValue('2027-03-02');

    await user.click(screen.getByRole('button', { name: 'Today' }));

    await waitFor(() => expect(router.state.location.search).toBe(`?branchId=${auckland.id}`));
    expect(await screen.findByText('AKL01 Auckland, Mon 1 Mar (today)')).toBeInTheDocument();

    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('HLZ01 Hamilton'));

    await waitFor(() => expect(router.state.location.search).toBe(`?branchId=${hamilton.id}`));
    expect(await screen.findByText('HLZ01 Hamilton, Mon 1 Mar (today)')).toBeInTheDocument();
    expect(requests.at(-1)?.pathname).toBe(`/api/branches/${hamilton.id}/board`);
  });

  it('opens the board an address names', async () => {
    const requests = serveBoard();
    renderApp(`/board?branchId=${auckland.id}&date=2027-03-05`);

    expect(await screen.findByText('AKL01 Auckland, Fri 5 Mar')).toBeInTheDocument();
    expect(requests[0]?.searchParams.get('date')).toBe('2027-03-05');
    expect(screen.getByLabelText('Date')).toHaveValue('2027-03-05');
    expect(screen.getByRole('button', { name: 'Today' })).toBeEnabled();
  });

  it('offers staff their own branch only', async () => {
    serveBoard();
    const { user } = renderApp('/board');
    await screen.findByText('AKL01 Auckland, Mon 1 Mar (today)');

    await user.click(screen.getByRole('combobox', { name: 'Branch' }));

    expect(await screen.findByRole('option', { name: 'AKL01 Auckland' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'HLZ01 Hamilton' })).not.toBeInTheDocument();
  });

  it('says so when the user may not see the branch', async () => {
    serveBoard();
    server.use(
      http.get('/api/branches/:id/board', () =>
        problem(403, 'FORBIDDEN', 'You cannot work at this branch.'),
      ),
    );
    renderApp(`/board?branchId=${hamilton.id}`);

    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Branch' })).toBeInTheDocument();
    expect(await screen.findByTitle('HLZ01 Hamilton')).toBeInTheDocument();
    expect(screen.queryByText(String(hamilton.id))).not.toBeInTheDocument();
  });

  it('reads the board again every minute, and on request', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: mondayNight });
    const requests = serveBoard();
    const { user } = renderApp('/board');
    await screen.findByText(
      'As of Mon 1 Mar 2027, 10:00 pm at the branch. Refreshes every minute.',
    );
    expect(requests).toHaveLength(1);
    server.use(
      http.get('/api/branches/:id/board', ({ request }) => {
        requests.push(new URL(request.url));
        return HttpResponse.json({ ...aucklandBoard, at: '2027-03-01T22:01:00+13:00' });
      }),
    );

    await vi.advanceTimersByTimeAsync(boardRefreshMs);

    expect(
      await screen.findByText(
        'As of Mon 1 Mar 2027, 10:01 pm at the branch. Refreshes every minute.',
      ),
    ).toBeInTheDocument();
    expect(requests).toHaveLength(2);

    await user.click(screen.getByRole('button', { name: /Refresh/ }));

    await waitFor(() => expect(requests).toHaveLength(3));
  });

  it('reads the board again when the hub says it changed, at most once a second', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: mondayNight });
    const requests = serveBoard();
    renderApp('/board');
    await screen.findByText(
      'As of Mon 1 Mar 2027, 10:00 pm at the branch. Refreshes every minute.',
    );
    expect(screen.getByText('Live')).toBeInTheDocument();
    expect(boardHub.branches()).toEqual([auckland.id]);

    act(() => boardHub.changed(auckland.id));
    await waitFor(() => expect(requests).toHaveLength(2));
    await vi.advanceTimersByTimeAsync(2_000);
    expect(requests).toHaveLength(2);

    // The first change is read at once; the rest of the second, together, when it is up.
    act(() => {
      boardHub.changed(auckland.id);
      boardHub.changed(auckland.id);
      boardHub.changed(hamilton.id);
      boardHub.changed(auckland.id);
    });
    await waitFor(() => expect(requests).toHaveLength(3));
    await vi.advanceTimersByTimeAsync(1_000);
    await waitFor(() => expect(requests).toHaveLength(4));
    await vi.advanceTimersByTimeAsync(5_000);
    expect(requests).toHaveLength(4);

    // Another branch's change is not this board's.
    act(() => boardHub.changed(hamilton.id));
    await vi.advanceTimersByTimeAsync(2_000);
    expect(requests).toHaveLength(4);
  });

  it('joins the board of the branch it shows, and leaves it', async () => {
    serveBoard(aucklandBoard, admin);
    const { router } = renderApp(`/board?branchId=${hamilton.id}`);
    await screen.findByText(/^HLZ01 Hamilton, /);
    expect(boardHub.branches()).toEqual([hamilton.id]);

    await act(() => router.navigate(`/board?branchId=${auckland.id}`));
    await screen.findByText(/^AKL01 Auckland, /);
    expect(boardHub.branches()).toEqual([auckland.id]);

    await act(() => router.navigate('/'));
    expect(boardHub.branches()).toEqual([]);
  });

  it('says when it is not live', async () => {
    boardHub.state = 'offline';
    serveBoard();
    renderApp('/board');

    expect(await screen.findByText('Not live')).toBeInTheDocument();
    expect(screen.queryByText('Live')).not.toBeInTheDocument();
  });
});

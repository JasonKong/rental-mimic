import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { TransferResponse } from '../../api/model';
import { aucklandStaff } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import { inTransitTransfer, requestedTransfer } from './transferTestData';

const path = `/transfers/${requestedTransfer.id}`;

/** GET /api/transfers/700 answers with whatever `current` holds at the time, and counts the reads. */
function serveTransfer(transfer: TransferResponse = requestedTransfer) {
  const current = { transfer, reads: 0 };
  server.use(
    signedInAs(aucklandStaff),
    http.get(path.replace('/transfers', '/api/transfers'), () => {
      current.reads += 1;
      return HttpResponse.json(current.transfer);
    }),
  );
  return current;
}

/** POST /api/transfers/700/<action> records what it is sent and answers with `answer`. */
function acceptAction(action: string, answer: () => Response) {
  const sent: { body?: unknown; ifMatch?: string | null; key?: string | null } = {};
  server.use(
    http.post(`/api/transfers/${requestedTransfer.id}/${action}`, async ({ request }) => {
      sent.ifMatch = request.headers.get('If-Match');
      sent.key = request.headers.get('Idempotency-Key');
      const text = await request.text();
      sent.body = text === '' ? undefined : JSON.parse(text);
      return answer();
    }),
  );
  return sent;
}

const actions = () => within(screen.getByRole('group', { name: 'Transfer actions' }));

describe('transfer page', () => {
  it('shows the branches, the times on their clocks, the note and the units', async () => {
    serveTransfer();
    renderApp(path);

    expect(await screen.findByRole('heading', { name: 'Transfer TRF-00012' })).toBeInTheDocument();
    expect(screen.getByText('Requested', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'AKL01 Auckland' })).toHaveAttribute(
      'href',
      '/branches/10',
    );
    expect(screen.getByRole('link', { name: 'HLZ01 Hamilton' })).toHaveAttribute(
      'href',
      '/branches/11',
    );
    expect(screen.getByText('Tue 2 Mar 2027, 9:00 am')).toBeInTheDocument();
    expect(screen.getByText('Wed 3 Mar 2027, 12:00 pm')).toBeInTheDocument();
    expect(screen.getByText('For the Hamilton job')).toBeInTheDocument();
    expect(screen.queryByText('Dispatched')).not.toBeInTheDocument();
    const units = within(screen.getByRole('region', { name: 'Units' }));
    expect(units.getByRole('link', { name: 'EXC-0001' })).toHaveAttribute('href', '/assets/70');
    expect(units.getByText('EXC-17 Mini excavator')).toBeInTheDocument();
    expect(
      actions()
        .getAllByRole('button')
        .map((b) => b.textContent),
    ).toEqual(['Dispatch', 'Cancel transfer']);
  });

  it('dispatches with the version it loaded and shows the transfer on its way', async () => {
    serveTransfer();
    const sent = acceptAction('dispatch', () => HttpResponse.json(inTransitTransfer));
    const { user } = renderApp(path);
    await screen.findByRole('heading', { name: 'Transfer TRF-00012' });

    await user.click(actions().getByRole('button', { name: 'Dispatch' }));
    expect(await screen.findByText('Dispatch 1 unit to HLZ01?')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Dispatch units' }));

    expect(await screen.findByText('Transfer TRF-00012 dispatched.')).toBeInTheDocument();
    expect(sent.ifMatch).toBe('"AAAAAAAAC1E="');
    expect(sent.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(screen.getByText('In transit', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(screen.getByText('Tue 2 Mar 2027, 8:45 am by Sam Staff')).toBeInTheDocument();
    expect(actions().queryAllByRole('button')).toHaveLength(0);
  });

  it('cancels with the reason given', async () => {
    serveTransfer();
    const cancelled: TransferResponse = {
      ...requestedTransfer,
      status: 'Cancelled',
      cancelledAt: '2027-03-01T21:00:00+13:00',
      cancelledBy: { id: 2, name: 'Noa North' },
      cancelReason: 'The truck is needed elsewhere',
      allowedActions: [],
    };
    const sent = acceptAction('cancel', () => HttpResponse.json(cancelled));
    const { user } = renderApp(path);
    await screen.findByRole('heading', { name: 'Transfer TRF-00012' });

    await user.click(actions().getByRole('button', { name: 'Cancel transfer' }));
    const dialog = within(await screen.findByRole('dialog'));
    await user.type(dialog.getByLabelText('Reason (optional)'), '  The truck is needed elsewhere ');
    await user.click(dialog.getByRole('button', { name: 'Cancel transfer' }));

    expect(await screen.findByText('Transfer TRF-00012 cancelled.')).toBeInTheDocument();
    expect(sent.body).toEqual({ reason: 'The truck is needed elsewhere' });
    expect(
      screen.getByText('Mon 1 Mar 2027, 9:00 pm by Noa North: The truck is needed elsewhere'),
    ).toBeInTheDocument();
  });

  it('loads the transfer again when someone else changed it first', async () => {
    const current = serveTransfer();
    acceptAction('dispatch', () => problem(412, 'STALE_VERSION', 'The transfer has changed.'));
    const { user } = renderApp(path);
    await screen.findByRole('heading', { name: 'Transfer TRF-00012' });

    await user.click(actions().getByRole('button', { name: 'Dispatch' }));
    current.transfer = inTransitTransfer;
    await user.click(await screen.findByRole('button', { name: 'Dispatch units' }));

    expect(await screen.findByText('Someone else changed this transfer.')).toBeInTheDocument();
    await waitFor(() => expect(current.reads).toBe(2));
    expect(await screen.findByText('In transit', { selector: '.ant-tag' })).toBeInTheDocument();
  });
});

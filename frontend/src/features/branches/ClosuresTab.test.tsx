import { screen, waitFor, within } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { ClosureRequest, ClosureResponse, MeResponse } from '../../api/model';
import {
  admin,
  anniversaryDay,
  auckland,
  aucklandStaff,
  australiaManager,
  north,
  northManager,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

const waitangiDay: ClosureRequest = { date: '2027-02-08', reason: 'Waitangi Day (observed)' };

/** The closures of Auckland, as a list the handlers below can change. */
async function openClosures(me: MeResponse, closures: ClosureResponse[] = [anniversaryDay]) {
  server.use(
    signedInAs(me),
    http.get(`/api/branches/${auckland.id}`, () => HttpResponse.json(auckland)),
    http.get(`/api/branches/${auckland.id}/closures`, () => HttpResponse.json(closures)),
  );
  const app = renderApp(`/branches/${auckland.id}?tab=closures`);
  await screen.findByText(anniversaryDay.reason);
  return { ...app, closures };
}

async function fillIn(user: UserEvent, closure: ClosureRequest) {
  await user.type(screen.getByLabelText('Date'), closure.date);
  await user.type(screen.getByLabelText('Reason'), closure.reason);
}

describe('branch closures', () => {
  it.each([
    ['staff', aucklandStaff],
    ['the manager of another region', australiaManager],
  ])('are read-only for %s', async (_, me) => {
    await openClosures(me);

    expect(screen.getByText(anniversaryDay.date)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add closure' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Remove/ })).not.toBeInTheDocument();
  });

  it('checks the form before sending', async () => {
    const { user } = await openClosures(northManager);

    await user.click(screen.getByRole('button', { name: 'Add closure' }));

    expect(await screen.findByText('Choose a date.')).toBeInTheDocument();
    expect(screen.getByText('Enter a reason.')).toBeInTheDocument();
  });

  it('adds a closure to the branch', async () => {
    let sent: unknown;
    const { user, closures } = await openClosures(northManager);
    server.use(
      http.post(`/api/branches/${auckland.id}/closures`, async ({ request }) => {
        sent = await request.json();
        const added = { id: 101, branchId: auckland.id, ...waitangiDay };
        closures.push(added);
        return HttpResponse.json(added, { status: 201 });
      }),
    );

    await fillIn(user, waitangiDay);
    await user.click(screen.getByRole('button', { name: 'Add closure' }));

    expect(await screen.findByText('AKL01 is closed on 2027-02-08.')).toBeInTheDocument();
    expect(sent).toEqual(waitangiDay);
    expect(await screen.findByRole('row', { name: /Waitangi Day/ })).toBeInTheDocument();
    expect(screen.getByLabelText('Reason')).toHaveValue('');
  });

  it("shows the API's error on the date", async () => {
    server.use(
      http.post(`/api/branches/${auckland.id}/closures`, () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          date: ['AKL01 is already closed on 2027-01-25.'],
        }),
      ),
    );
    const { user } = await openClosures(admin);

    await fillIn(user, { date: anniversaryDay.date, reason: 'Again' });
    await user.click(screen.getByRole('button', { name: 'Add closure' }));

    expect(await screen.findByText('AKL01 is already closed on 2027-01-25.')).toBeInTheDocument();
    expect(screen.getByLabelText('Date')).toHaveAttribute('aria-invalid', 'true');
  });

  it('offers the whole region to its manager and says what was skipped', async () => {
    let sent: unknown;
    server.use(
      http.post(`/api/regions/${north.id}/closures`, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({
          added: [{ id: 102, branchId: auckland.id, ...waitangiDay }],
          skippedBranchIds: [11],
        });
      }),
    );
    const { user } = await openClosures(northManager);

    await fillIn(user, waitangiDay);
    await user.click(screen.getByRole('checkbox', { name: 'Every branch in North' }));
    await user.click(screen.getByRole('button', { name: 'Add closure' }));

    expect(await screen.findByText('Closure added to 1 branch in North.')).toBeInTheDocument();
    expect(
      screen.getByText('1 branch already had a closure that day and kept it.'),
    ).toBeInTheDocument();
    expect(sent).toEqual(waitangiDay);
  });

  it('removes a closure once confirmed', async () => {
    const { user, closures } = await openClosures(admin);
    let removed = false;
    server.use(
      http.delete(`/api/branches/${auckland.id}/closures/${anniversaryDay.id}`, () => {
        removed = true;
        closures.splice(0, 1);
        return new HttpResponse(null, { status: 204 });
      }),
    );

    await user.click(screen.getByRole('button', { name: 'Remove the closure on 2027-01-25' }));
    const confirm = await screen.findByRole('tooltip');
    await user.click(within(confirm).getByRole('button', { name: 'Remove' }));

    await waitFor(() => expect(removed).toBe(true));
    expect(await screen.findByText('No closures.')).toBeInTheDocument();
  });
});

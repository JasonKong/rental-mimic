import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { ServiceDueItem } from '../../api/model';
import { admin, auckland, aucklandStaff, north } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

const overdue: ServiceDueItem = {
  assetId: 1,
  assetTag: 'EXC-0001',
  productId: 5,
  productName: 'Mini excavator',
  lastService: '2026-06-01',
  dueOn: '2026-11-28',
  daysOverdue: 93,
  serviceMinutes: 1440,
  scheduledAt: null,
  unavailable: null,
};
const repairing: ServiceDueItem = {
  ...overdue,
  assetId: 2,
  assetTag: 'EXC-0002',
  daysOverdue: -27,
  dueOn: '2027-03-28',
  unavailable: 'UnderRepair',
};

function serve(items: ServiceDueItem[] = [overdue, repairing]) {
  const asked: string[] = [];
  server.use(
    http.get(`/api/branches/${auckland.id}`, () => HttpResponse.json(auckland)),
    http.get('/api/regions', () => HttpResponse.json([north])),
    http.get(`/api/branches/${auckland.id}/service-due`, ({ request }) => {
      asked.push(new URL(request.url).searchParams.get('within') ?? '');
      return HttpResponse.json(items);
    }),
  );
  return asked;
}

const path = `/branches/${auckland.id}?tab=service`;

describe('service due', () => {
  it('lists the units with how overdue they are and why one cannot be serviced', async () => {
    const asked = serve();
    server.use(signedInAs(aucklandStaff));
    renderApp(path);

    expect(await screen.findByText('EXC-0001')).toBeInTheDocument();
    expect(screen.getByText('93 days overdue')).toBeInTheDocument();
    expect(screen.getByText('Due in 27 days')).toBeInTheDocument();
    expect(screen.getByText('Under repair')).toBeInTheDocument();
    expect(asked).toEqual(['14']);
    expect(screen.queryByRole('button', { name: 'Book service' })).toBeNull();
  });

  it('says when nothing is due, and asks again for another range', async () => {
    const asked = serve([]);
    server.use(signedInAs(aucklandStaff));
    const { user } = renderApp(path);

    expect(await screen.findByText('No units are due for service.')).toBeInTheDocument();
    await user.click(screen.getByRole('combobox', { name: 'Which units' }));
    await user.click(await screen.findByText('Due now or within 60 days'));

    await waitFor(() => expect(asked).toEqual(['14', '60']));
  });

  it('lets a manager book a service that starts tomorrow and lasts the usual time', async () => {
    serve();
    let sent: unknown;
    let key: string | null = null;
    server.use(
      signedInAs(admin),
      http.post('/api/assets/1/service', async ({ request }) => {
        sent = await request.json();
        key = request.headers.get('Idempotency-Key');
        return HttpResponse.json(
          { groupId: 'g', branchId: auckland.id, startAt: '', endAt: '', note: '', assets: [] },
          { status: 201 },
        );
      }),
    );
    const { user } = renderApp(path);

    await user.click((await screen.findAllByRole('button', { name: 'Book service' }))[0]!);
    const dialog = await screen.findByRole('dialog', { hidden: true });
    await user.click(within(dialog).getByRole('button', { name: 'Book', hidden: true }));

    expect(await screen.findByText('Service of EXC-0001 booked.')).toBeInTheDocument();
    const body = sent as { startAt: string; endAt: string; note: null };
    expect(body.startAt).toMatch(/T08:00$/);
    expect(body.endAt.slice(0, 10) > body.startAt.slice(0, 10)).toBe(true);
    expect(body.note).toBeNull();
    expect(key).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('shows the API’s conflict on the start and books nothing', async () => {
    serve();
    server.use(
      signedInAs(admin),
      http.post('/api/assets/1/service', () =>
        problem(
          409,
          'CONFLICT',
          'The unit is booked in this period.',
          undefined,
          'Booked: EXC-0001.',
        ),
      ),
    );
    const { user } = renderApp(path);

    await user.click((await screen.findAllByRole('button', { name: 'Book service' }))[0]!);
    const dialog = await screen.findByRole('dialog', { hidden: true });
    await user.click(within(dialog).getByRole('button', { name: 'Book', hidden: true }));

    expect(await within(dialog).findByText('Booked: EXC-0001.')).toBeInTheDocument();
  });

  it('does not offer to book a unit under repair', async () => {
    serve();
    server.use(signedInAs(admin));
    renderApp(path);

    await screen.findByText('EXC-0002');

    const buttons = screen.getAllByRole('button', { name: 'Book service' });
    expect(buttons[1]).toBeDisabled();
  });
});

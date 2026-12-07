import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { MeResponse } from '../../api/model';
import {
  admin,
  aucklandStaff,
  default2026,
  harbour2026,
  north2026,
  priceListSummaryOf,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

async function openLists(me: MeResponse) {
  server.use(
    signedInAs(me),
    http.get('/api/price-lists', () =>
      HttpResponse.json([default2026, priceListSummaryOf(north2026), harbour2026]),
    ),
  );
  const app = renderApp('/price-lists');
  await screen.findByRole('link', { name: 'North 2026' });
  return app;
}

describe('price lists', () => {
  it('shows every list with its region or customer, currency, start and size', async () => {
    await openLists(aucklandStaff);

    const [shared, customers] = screen.getAllByRole('table');
    const rowsOf = (table: HTMLElement) =>
      within(table)
        .getAllByRole('row')
        .slice(1)
        .map((row) => row.textContent);
    expect(rowsOf(shared!)).toEqual([
      'Default 2026DefaultNZD1 Jan 202660',
      'North 2026NorthNZD1 Jan 20262',
    ]);
    expect(rowsOf(customers!)).toEqual(['Harbour 2026Harbour Builders LtdNZD1 Jan 202612']);
    expect(screen.getByRole('link', { name: 'Harbour Builders Ltd' })).toHaveAttribute(
      'href',
      '/customers/42',
    );
    expect(screen.getByRole('link', { name: 'Default 2026' })).toHaveAttribute(
      'href',
      '/price-lists/1',
    );
    expect(screen.queryByRole('button', { name: /New version/ })).not.toBeInTheDocument();
  });

  it('checks a new version starts after the list it copies, and sends nothing', async () => {
    // No POST handler: a request would fail the test as unhandled.
    const { user } = await openLists(admin);
    await user.click(screen.getByRole('button', { name: 'New version of North 2026' }));
    const dialog = await screen.findByRole('dialog');

    await user.click(within(dialog).getByRole('button', { name: 'Create version' }));
    expect(await within(dialog).findByText('Enter a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Choose a date.')).toBeInTheDocument();

    await user.type(within(dialog).getByLabelText('Valid from'), '2026-01-01');
    await user.click(within(dialog).getByRole('button', { name: 'Create version' }));
    expect(
      await within(dialog).findByText(
        'Use a date after 1 Jan 2026, when the list it copies starts.',
      ),
    ).toBeInTheDocument();
  });

  it("puts the API's error on the date", async () => {
    server.use(
      http.post(`/api/price-lists/${north2026.id}/copy`, () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          validFrom: ['Another list for this region starts on this date.'],
        }),
      ),
    );
    const { user } = await openLists(admin);
    await user.click(screen.getByRole('button', { name: 'New version of North 2026' }));
    const dialog = await screen.findByRole('dialog');

    await user.type(within(dialog).getByLabelText('Name'), 'North from July 2027');
    await user.type(within(dialog).getByLabelText('Valid from'), '2027-07-01');
    await user.click(within(dialog).getByRole('button', { name: 'Create version' }));

    expect(
      await within(dialog).findByText('Another list for this region starts on this date.'),
    ).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Valid from')).toHaveAttribute('aria-invalid', 'true');
  });

  it('copies a list and opens the new version', async () => {
    let sent: unknown;
    const copy = { ...north2026, id: 4, name: 'North from July 2027', validFrom: '2027-07-01' };
    server.use(
      http.post(`/api/price-lists/${north2026.id}/copy`, async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json(copy, { status: 201 });
      }),
      http.get('/api/price-lists/4', () => HttpResponse.json(copy)),
    );
    const { router, user } = await openLists(admin);
    await user.click(screen.getByRole('button', { name: 'New version of North 2026' }));
    const dialog = await screen.findByRole('dialog');

    await user.type(within(dialog).getByLabelText('Name'), copy.name);
    await user.type(within(dialog).getByLabelText('Valid from'), copy.validFrom);
    await user.click(within(dialog).getByRole('button', { name: 'Create version' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/price-lists/4'));
    expect(sent).toEqual({ name: copy.name, validFrom: copy.validFrom });
    expect(await screen.findByText('Price list North from July 2027 created.')).toBeInTheDocument();
    expect(
      await screen.findByRole('heading', { name: 'North from July 2027' }),
    ).toBeInTheDocument();
    expect(screen.getByText('North region, NZD, valid from 1 Jul 2027')).toBeInTheDocument();
  });
});

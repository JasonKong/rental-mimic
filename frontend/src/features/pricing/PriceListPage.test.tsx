import { screen, waitFor } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type {
  AdjustRatesRequest,
  PriceListResponse,
  UpdatePriceRatesRequest,
} from '../../api/model';
import { admin, aucklandStaff, north2026, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

/** GET /api/price-lists/3 answers with whatever `current` holds at the time. */
function serveNorth(current: { list: PriceListResponse } = { list: north2026 }) {
  server.use(http.get(`/api/price-lists/${north2026.id}`, () => HttpResponse.json(current.list)));
  return current;
}

async function openEditor() {
  serveNorth();
  server.use(signedInAs(admin));
  const app = renderApp(`/price-lists/${north2026.id}`);
  await screen.findByLabelText('Day rate for EXC-17');
  return app;
}

const cell = (name: string) => screen.getByLabelText(name);

async function retype(user: UserEvent, name: string, text: string) {
  await user.clear(cell(name));
  if (text !== '') {
    await user.type(cell(name), text);
  }
}

describe('price list editor', () => {
  it.each([
    ['staff', aucklandStaff],
    ['a region manager', northManager],
  ])('shows %s the rates without a way to change them', async (_, me) => {
    serveNorth();
    server.use(signedInAs(me));
    renderApp(`/price-lists/${north2026.id}`);

    expect(await screen.findByRole('cell', { name: '2016.00' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'Not priced' })).toBeInTheDocument();
    expect(
      screen.getByText('Rates are in NZD, without tax. Only an admin can change them.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save rates' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /New version/ })).not.toBeInTheDocument();
  });

  it('highlights changed cells until they are put back or discarded', async () => {
    const { user } = await openEditor();
    expect(screen.getByText('North region, NZD, valid from 1 Jan 2026')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save rates' })).toBeDisabled();

    await retype(user, 'Day rate for EXC-17', '175');
    await user.type(cell('Half-day rate for EXC-17'), '100');

    expect(cell('Day rate for EXC-17')).toHaveClass('rate-changed');
    expect(cell('Half-day rate for EXC-17')).toHaveClass('rate-changed');
    expect(cell('Week rate for EXC-17')).not.toHaveClass('rate-changed');
    expect(screen.getByText('2 changed rates')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save rates' })).toBeEnabled();

    // The same amount, typed another way, is no change.
    await retype(user, 'Day rate for EXC-17', '168');
    expect(cell('Day rate for EXC-17')).not.toHaveClass('rate-changed');
    expect(screen.getByText('1 changed rate')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Discard changes' }));
    expect(cell('Half-day rate for EXC-17')).toHaveValue('');
    expect(cell('Half-day rate for EXC-17')).not.toHaveClass('rate-changed');
    expect(screen.getByText('No changes')).toBeInTheDocument();
  });

  it('shows what is wrong before sending anything', async () => {
    // No PUT handler: a request would fail the test as unhandled.
    const { user } = await openEditor();

    await user.type(cell('Day rate for PMS-5'), '50');
    await retype(user, 'Week rate for EXC-17', '672.005');
    await user.click(screen.getByRole('button', { name: 'Save rates' }));

    expect(await screen.findByText('Some rates need fixing.')).toBeInTheDocument();
    expect(screen.getAllByText('Enter an amount.')).toHaveLength(3);
    expect(screen.getByText('Enter an amount in whole cents, such as 180.00.')).toBeInTheDocument();
    expect(cell('Week rate for EXC-17')).toHaveAttribute('aria-invalid', 'true');

    // Fixing a cell clears its error.
    await retype(user, 'Week rate for EXC-17', '672');
    expect(
      screen.queryByText('Enter an amount in whole cents, such as 180.00.'),
    ).not.toBeInTheDocument();
  });

  it('saves every priced product at once, with the version that was loaded', async () => {
    const current = serveNorth();
    let sent: UpdatePriceRatesRequest | undefined;
    let ifMatch: string | null = null;
    server.use(
      signedInAs(admin),
      http.put(`/api/price-lists/${north2026.id}/rates`, async ({ request }) => {
        ifMatch = request.headers.get('If-Match');
        sent = (await request.json()) as UpdatePriceRatesRequest;
        current.list = {
          ...north2026,
          version: 'AAAAAAAAF9I=',
          rows: north2026.rows.map((row) => {
            const rate = sent?.rates.find((r) => r.productId === row.productId);
            return {
              ...row,
              rates: rate
                ? {
                    halfDayRate: rate.halfDayRate ?? null,
                    dayRate: rate.dayRate,
                    weekRate: rate.weekRate,
                    monthRate: rate.monthRate,
                    weekendRate: rate.weekendRate ?? null,
                    longTermRate: rate.longTermRate ?? null,
                    minimumCharge: rate.minimumCharge,
                  }
                : null,
            };
          }),
        };
        return HttpResponse.json(current.list);
      }),
    );
    const { user } = renderApp(`/price-lists/${north2026.id}`);
    await screen.findByLabelText('Day rate for EXC-17');

    await retype(user, 'Day rate for EXC-17', '175');
    for (const field of ['Half-day', 'Day', 'Week', 'Month']) {
      await retype(user, `${field} rate for LDR-1`, '');
    }
    await retype(user, 'Minimum charge for LDR-1', '');
    for (const [field, text] of [
      ['Day rate', '50'],
      ['Week rate', '200'],
      ['Month rate', '600'],
      ['Minimum charge', '40'],
    ] as const) {
      await user.type(cell(`${field} for PMS-5`), text);
    }
    await user.click(screen.getByRole('button', { name: 'Save rates' }));

    expect(await screen.findByText('Rates of North 2026 saved.')).toBeInTheDocument();
    expect(ifMatch).toBe(`"${north2026.version}"`);
    expect(sent).toEqual({
      rates: [
        {
          productId: 50,
          halfDayRate: null,
          dayRate: '175.00',
          weekRate: '672.00',
          monthRate: '2016.00',
          weekendRate: '336.00',
          longTermRate: '1680.00',
          minimumCharge: '0.00',
        },
        {
          productId: 52,
          halfDayRate: null,
          dayRate: '50.00',
          weekRate: '200.00',
          monthRate: '600.00',
          weekendRate: null,
          longTermRate: null,
          minimumCharge: '40.00',
        },
      ],
    });
    // The grid starts afresh from the saved version.
    await waitFor(() => expect(screen.getByText('No changes')).toBeInTheDocument());
    expect(cell('Day rate for EXC-17')).toHaveValue('175.00');
    expect(cell('Day rate for LDR-1')).toHaveValue('');
  });

  it("puts the API's field errors on the cells of the products they name", async () => {
    serveNorth();
    server.use(
      signedInAs(admin),
      http.put(`/api/price-lists/${north2026.id}/rates`, () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          'rates[0].weekendRate': ['A weekend costs at least a day.'],
          'rates[1].halfDayRate': ['A half day costs no more than a day.'],
        }),
      ),
    );
    const { user } = renderApp(`/price-lists/${north2026.id}`);
    await screen.findByLabelText('Day rate for EXC-17');

    await retype(user, 'Half-day rate for LDR-1', '160');
    await retype(user, 'Weekend rate for EXC-17', '160');
    await user.click(screen.getByRole('button', { name: 'Save rates' }));

    expect(await screen.findByText('A half day costs no more than a day.')).toBeInTheDocument();
    expect(cell('Half-day rate for LDR-1')).toHaveAttribute('aria-invalid', 'true');
    expect(cell('Half-day rate for EXC-17')).not.toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByText('A weekend costs at least a day.')).toBeInTheDocument();
    expect(cell('Weekend rate for EXC-17')).toHaveAttribute('aria-invalid', 'true');
  });

  it('reloads the list when someone else saved it first', async () => {
    const current = serveNorth();
    server.use(
      signedInAs(admin),
      http.put(`/api/price-lists/${north2026.id}/rates`, () => {
        const [excavator, ...rest] = north2026.rows;
        current.list = {
          ...north2026,
          version: 'AAAAAAAAF9M=',
          rows: [{ ...excavator!, rates: { ...excavator!.rates!, dayRate: '170.00' } }, ...rest],
        };
        return problem(412, 'STALE_VERSION', 'The record has changed since you loaded it.');
      }),
    );
    const { user } = renderApp(`/price-lists/${north2026.id}`);
    await screen.findByLabelText('Day rate for EXC-17');

    await retype(user, 'Week rate for EXC-17', '700');
    await user.click(screen.getByRole('button', { name: 'Save rates' }));

    expect(await screen.findByText('Someone else changed this price list.')).toBeInTheDocument();
    await waitFor(() => expect(cell('Day rate for EXC-17')).toHaveValue('170.00'));
    expect(cell('Week rate for EXC-17')).toHaveValue('672.00');
    expect(screen.getByText('No changes')).toBeInTheDocument();
  });

  it('adjusts the selected products through the API and highlights the result', async () => {
    let sent: AdjustRatesRequest | undefined;
    server.use(
      http.post('/api/pricing/adjust-rates', async ({ request }) => {
        sent = (await request.json()) as AdjustRatesRequest;
        return HttpResponse.json({
          rates: [
            {
              productId: 51,
              halfDayRate: '104.50',
              dayRate: '173.80',
              weekRate: '695.20',
              monthRate: '2085.60',
              weekendRate: null,
              longTermRate: null,
              minimumCharge: '0.00',
            },
          ],
        });
      }),
    );
    const { user } = await openEditor();
    expect(screen.getByRole('checkbox', { name: 'Select PMS-5' })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Adjust/ })).toBeDisabled();

    await user.click(screen.getByRole('checkbox', { name: 'Select LDR-1' }));
    await user.type(screen.getByLabelText('Percent'), '10');
    await user.click(screen.getByRole('button', { name: 'Adjust 1 products' }));

    await waitFor(() => expect(cell('Day rate for LDR-1')).toHaveValue('173.80'));
    expect(sent).toEqual({
      percent: 10,
      rates: [
        {
          productId: 51,
          halfDayRate: '95.00',
          dayRate: '158.00',
          weekRate: '632.00',
          monthRate: '1896.00',
          weekendRate: null,
          longTermRate: null,
          minimumCharge: '0.00',
        },
      ],
    });
    expect(cell('Day rate for LDR-1')).toHaveClass('rate-changed');
    expect(cell('Minimum charge for LDR-1')).not.toHaveClass('rate-changed');
    expect(cell('Day rate for EXC-17')).toHaveValue('168.00');
    expect(screen.getByText('4 changed rates')).toBeInTheDocument();
  });

  it("shows the API's error on the percentage", async () => {
    server.use(
      http.post('/api/pricing/adjust-rates', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          percent: ['Use -50 to 100 percent, to two decimal places.'],
        }),
      ),
    );
    const { user } = await openEditor();

    await user.click(screen.getByRole('checkbox', { name: 'Select EXC-17' }));
    await user.type(screen.getByLabelText('Percent'), '150');
    await user.click(screen.getByRole('button', { name: 'Adjust 1 products' }));

    expect(
      await screen.findByText('Use -50 to 100 percent, to two decimal places.'),
    ).toBeInTheDocument();
    expect(cell('Day rate for EXC-17')).toHaveValue('168.00');
  });

  it('shows Not found for a list that does not exist', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get('/api/price-lists/99', () =>
        problem(404, 'NOT_FOUND', 'The price list was not found.'),
      ),
    );
    renderApp('/price-lists/99');
    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });
});

import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { MeResponse, WeekHours } from '../../api/model';
import {
  admin,
  auckland,
  aucklandStaff,
  australiaManager,
  northManager,
  standardWeek,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

async function openHours(me: MeResponse) {
  server.use(
    signedInAs(me),
    http.get(`/api/branches/${auckland.id}`, () => HttpResponse.json(auckland)),
    http.get(`/api/branches/${auckland.id}/opening-hours`, () => HttpResponse.json(standardWeek)),
  );
  const app = renderApp(`/branches/${auckland.id}?tab=hours`);
  await screen.findByText(/Local time in Pacific\/Auckland/);
  return app;
}

describe('opening hours grid', () => {
  it('shows the week, with closed days switched off', async () => {
    await openHours(northManager);

    expect(screen.getByRole('checkbox', { name: 'Monday' })).toBeChecked();
    expect(screen.getByLabelText('Monday opens at')).toHaveValue('07:30');
    expect(screen.getByLabelText('Saturday closes at')).toHaveValue('12:00');
    expect(screen.getByRole('checkbox', { name: 'Sunday' })).not.toBeChecked();
    expect(screen.getByLabelText('Sunday opens at')).toBeDisabled();
  });

  it('opens a closed day with default hours', async () => {
    const { user } = await openHours(northManager);

    await user.click(screen.getByRole('checkbox', { name: 'Sunday' }));

    expect(screen.getByLabelText('Sunday opens at')).toBeEnabled();
    expect(screen.getByLabelText('Sunday opens at')).toHaveValue('08:00');
    expect(screen.getByLabelText('Sunday closes at')).toHaveValue('17:00');
  });

  it('checks that a day closes after it opens, and sends nothing until it does', async () => {
    // No PUT handler: a request would fail the test as unhandled.
    const { user } = await openHours(northManager);
    const closes = screen.getByLabelText('Friday closes at');

    await user.clear(closes);
    await user.type(closes, '07:00');
    await user.click(screen.getByRole('button', { name: 'Save hours' }));

    expect(await screen.findByText('Closing time must be after opening time.')).toBeInTheDocument();
    expect(closes).toHaveAttribute('aria-invalid', 'true');
  });

  it('sends the open days and puts errors on the row they are about', async () => {
    let sent: WeekHours | undefined;
    server.use(
      http.put(`/api/branches/${auckland.id}/opening-hours`, async ({ request }) => {
        sent = (await request.json()) as WeekHours;
        // days[1] is the second day sent: Wednesday, because Tuesday is now closed.
        return problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          'days[1].closesAt': ['Use whole minutes.'],
        });
      }),
    );
    const { user } = await openHours(admin);

    await user.click(screen.getByRole('checkbox', { name: 'Tuesday' }));
    await user.click(screen.getByRole('button', { name: 'Save hours' }));

    expect(await screen.findByText('Use whole minutes.')).toBeInTheDocument();
    expect(screen.getByLabelText('Wednesday closes at')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByLabelText('Tuesday closes at')).not.toHaveAttribute('aria-invalid');
    expect(sent?.days.map((day) => day.dayOfWeek)).toEqual([
      'Monday',
      'Wednesday',
      'Thursday',
      'Friday',
      'Saturday',
    ]);
    expect(sent?.days[0]).toEqual({
      dayOfWeek: 'Monday',
      opensAt: '07:30:00',
      closesAt: '17:00:00',
    });
  });

  it('saves the week', async () => {
    server.use(
      http.put(`/api/branches/${auckland.id}/opening-hours`, async ({ request }) =>
        HttpResponse.json(await request.json()),
      ),
    );
    const { user } = await openHours(northManager);

    await user.click(screen.getByRole('checkbox', { name: 'Saturday' }));
    await user.click(screen.getByRole('button', { name: 'Save hours' }));

    expect(await screen.findByText('Opening hours saved.')).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Saturday' })).not.toBeChecked();
  });

  it.each([
    ['staff', aucklandStaff],
    ['the manager of another region', australiaManager],
  ])('shows %s the hours as a table', async (_, me) => {
    await openHours(me);

    expect(screen.queryByRole('button', { name: 'Save hours' })).not.toBeInTheDocument();
    const monday = screen.getByRole('row', { name: /Monday/ });
    expect(within(monday).getByText('07:30 to 17:00')).toBeInTheDocument();
    const sunday = screen.getByRole('row', { name: /Sunday/ });
    expect(within(sunday).getByText('Closed')).toBeInTheDocument();
  });
});

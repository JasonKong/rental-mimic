import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { AvailabilityCalendarResponse, CalendarDayAvailability } from '../../api/model';
import { admin, auckland, aucklandStaff, miniExcavator } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import { addDays, todayAt } from './availabilityParams';
import { lastQuery, queryOf, record, serveLookups } from './availabilityTestData';

/** Open 7 to 5 every day but Sunday and a stocktake on 10 March; busy on 2 and 3 March. */
function monthOf(month: string, inService = 3): AvailabilityCalendarResponse {
  const days: CalendarDayAvailability[] = [];
  for (let date = `${month}-01`; date.startsWith(month); date = addDays(date, 1)) {
    const sunday = new Date(`${date}T00:00:00Z`).getUTCDay() === 0;
    const stocktake = date === '2027-03-10';
    const open = !sunday && !stocktake;
    days.push({
      date,
      isOpen: open,
      opensAt: open ? '07:00:00' : null,
      closesAt: open ? '17:00:00' : null,
      closureReason: stocktake ? 'Stocktake' : null,
      free: !open ? null : date === '2027-03-02' ? 1 : date === '2027-03-03' ? 0 : inService,
    });
  }

  return { branchId: auckland.id, productId: miniExcavator.id, month, inService, days };
}

function serveCalendar(inService = 3) {
  serveLookups();
  return record('/api/availability/calendar', (params) =>
    monthOf(params.get('month') ?? '', inService),
  );
}

const view = `branchId=${auckland.id}&productId=${miniExcavator.id}`;

describe('availability calendar', () => {
  it('colours each day by how much is free and links it to the timeline', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCalendar();
    renderApp(`/availability/calendar?${view}&month=2027-03`);

    const grid = await screen.findByRole('table', { name: 'Availability in March 2027' });
    expect(lastQuery(requests)).toEqual({
      branchId: String(auckland.id),
      productId: String(miniExcavator.id),
      month: '2027-03',
    });
    const cell = (name: string) => within(grid).getByRole('cell', { name });
    expect(cell('Mon 1 Mar: 3 of 3 free')).toHaveAttribute('data-availability', 'all');
    expect(cell('Tue 2 Mar: 1 of 3 free')).toHaveAttribute('data-availability', 'some');
    expect(cell('Wed 3 Mar: 0 of 3 free')).toHaveAttribute('data-availability', 'none');
    expect(cell('Sun 7 Mar: Closed')).toHaveAttribute('data-availability', 'closed');
    expect(cell('Wed 10 Mar: Closed: Stocktake')).toHaveAttribute('data-availability', 'closed');
    expect(within(cell('Tue 2 Mar: 1 of 3 free')).getByRole('link')).toHaveAttribute(
      'href',
      `/availability/timeline?${view}&start=2027-03-02`,
    );
    expect(within(cell('Tue 2 Mar: 1 of 3 free')).getByText('07:00–17:00')).toBeInTheDocument();
    expect(screen.getByText(/^3 in service\./)).toBeInTheDocument();
  });

  it('moves between months through the URL', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCalendar();
    const { router, user } = renderApp(`/availability/calendar?${view}&month=2027-12`);
    await screen.findByRole('table', { name: 'Availability in December 2027' });

    await user.click(screen.getByRole('button', { name: 'Next month' }));

    expect(
      await screen.findByRole('table', { name: 'Availability in January 2028' }),
    ).toBeVisible();
    expect(queryOf(router.state.location.search)).toMatchObject({ month: '2028-01' });
    expect(lastQuery(requests)).toMatchObject({ month: '2028-01' });

    await user.click(screen.getByRole('button', { name: 'Previous month' }));
    await user.click(screen.getByRole('button', { name: 'Previous month' }));
    expect(
      await screen.findByRole('table', { name: 'Availability in November 2027' }),
    ).toBeVisible();
  });

  it("starts at this month on the branch's calendar and waits for a product", async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveCalendar();
    const { router, user } = renderApp('/availability/calendar');

    expect(await screen.findByText('Choose a product.')).toBeInTheDocument();
    expect(requests).toHaveLength(0);

    await user.click(screen.getByRole('combobox', { name: 'Product' }));
    await user.click(await screen.findByTitle('EXC-17 Mini excavator'));

    const month = todayAt(auckland.timeZoneId).slice(0, 7);
    await waitFor(() =>
      expect(queryOf(router.state.location.search)).toEqual({
        branchId: String(auckland.id),
        productId: String(miniExcavator.id),
        month,
      }),
    );
    expect(await screen.findByRole('table')).toBeVisible();
    expect(lastQuery(requests)).toMatchObject({ month });
  });

  it('says so when no unit is in service, and asks an admin for a branch', async () => {
    server.use(signedInAs(admin));
    serveCalendar(0);
    const { router, user } = renderApp(`/availability/calendar?productId=${miniExcavator.id}`);

    expect(await screen.findByText('Choose a branch and a product.')).toBeInTheDocument();
    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));

    expect(
      await screen.findByText('No units of this product are in service at this branch.'),
    ).toBeInTheDocument();
    expect(queryOf(router.state.location.search)).toMatchObject({ branchId: String(auckland.id) });
  });

  it('switches to the timeline with the same branch and product', async () => {
    server.use(signedInAs(aucklandStaff));
    serveCalendar();
    record('/api/availability/timeline', () => ({
      branchId: auckland.id,
      productId: miniExcavator.id,
      from: '2027-03-01T00:00:00+13:00',
      to: '2027-03-08T00:00:00+13:00',
      turnaroundMinutes: 90,
      assets: [],
    }));
    const { router, user } = renderApp(`/availability/calendar?${view}&month=2027-03`);
    await screen.findByRole('table');

    await user.click(screen.getByText('Timeline'));

    await waitFor(() => expect(router.state.location.pathname).toBe('/availability/timeline'));
    expect(queryOf(router.state.location.search)).toEqual({
      branchId: String(auckland.id),
      productId: String(miniExcavator.id),
    });
  });
});

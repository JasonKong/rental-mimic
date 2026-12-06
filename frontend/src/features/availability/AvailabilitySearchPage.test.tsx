import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { BranchAvailability, ProductAvailability } from '../../api/model';
import { admin, auckland, aucklandStaff, hamilton } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import { addDays, todayAt } from './availabilityParams';
import { lastQuery, queryOf, record, serveLookups } from './availabilityTestData';

const excavators: ProductAvailability = {
  productId: 50,
  sku: 'EXC-17',
  name: 'Mini excavator',
  inService: 3,
  free: 1,
};
const loaders: ProductAvailability = {
  productId: 51,
  sku: 'LDR-1',
  name: 'Compact loader',
  inService: 2,
  free: 0,
};

function serveSearch() {
  serveLookups();
  return record('/api/availability/search', (params) => ({
    items: [excavators, loaders],
    page: Number(params.get('page')),
    pageSize: Number(params.get('pageSize')),
    total: 2,
  }));
}

const period = 'from=2027-03-02T08%3A00&to=2027-03-05T12%3A00';

describe('availability search', () => {
  it("starts at the user's branch, tomorrow from 8 am to 5 pm on the branch clock", async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveSearch();
    const tomorrow = addDays(todayAt(auckland.timeZoneId), 1);

    renderApp('/availability');

    expect(await screen.findByText('1 of 3 free')).toBeInTheDocument();
    expect(lastQuery(requests)).toEqual({
      branchId: String(auckland.id),
      from: `${tomorrow}T08:00`,
      to: `${tomorrow}T17:00`,
      page: '1',
      pageSize: '20',
    });
    expect(screen.getByLabelText('From')).toHaveValue(`${tomorrow}T08:00`);
    expect(
      screen.getByText("Times are on the branch's clock (Pacific/Auckland)."),
    ).toBeInTheDocument();
    const row = screen.getByRole('row', { name: /EXC-17 Mini excavator/ });
    expect(within(row).getByRole('link', { name: 'Calendar' })).toHaveAttribute(
      'href',
      `/availability/calendar?branchId=${auckland.id}&productId=50&month=${tomorrow.slice(0, 7)}`,
    );
    expect(within(row).getByRole('link', { name: 'Timeline' })).toHaveAttribute(
      'href',
      `/availability/timeline?branchId=${auckland.id}&productId=50&start=${tomorrow}`,
    );
    expect(within(row).queryByRole('button', { name: 'Check nearby branches' })).toBeNull();
  });

  it('asks for what the URL says and keeps a new filter in the URL from page 1', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveSearch();
    const { router, user } = renderApp(
      `/availability?branchId=${hamilton.id}&${period}&categoryId=20&q=lift&page=2`,
    );

    expect(await screen.findByText('0 of 2 free')).toBeInTheDocument();
    expect(lastQuery(requests)).toEqual({
      branchId: String(hamilton.id),
      from: '2027-03-02T08:00',
      to: '2027-03-05T12:00',
      categoryId: '20',
      q: 'lift',
      page: '2',
      pageSize: '20',
    });

    await user.click(screen.getByRole('combobox', { name: 'Category' }));
    await user.click(await screen.findByTitle('Earthmoving / Loaders'));

    await waitFor(() =>
      expect(queryOf(router.state.location.search)).toEqual({
        branchId: String(hamilton.id),
        from: '2027-03-02T08:00',
        to: '2027-03-05T12:00',
        categoryId: '22',
        q: 'lift',
      }),
    );
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ categoryId: '22', page: '1' }));
  });

  it('changes the period from the date-time boxes, and asks nothing while the end is too soon', async () => {
    server.use(signedInAs(aucklandStaff));
    const requests = serveSearch();
    const { router } = renderApp(`/availability?branchId=${auckland.id}&${period}`);
    await screen.findByText('1 of 3 free');

    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2027-03-06T12:00' } });
    await waitFor(() =>
      expect(queryOf(router.state.location.search)).toMatchObject({ to: '2027-03-06T12:00' }),
    );
    await waitFor(() => expect(lastQuery(requests)).toMatchObject({ to: '2027-03-06T12:00' }));
    const asked = requests.length;

    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2027-03-01T12:00' } });

    expect(await screen.findByText('End after the start.')).toBeInTheDocument();
    expect(screen.queryByText('1 of 3 free')).toBeNull();
    expect(requests).toHaveLength(asked);
  });

  it('waits for a branch when the user has no home branch', async () => {
    server.use(signedInAs(admin));
    const requests = serveSearch();
    const { router, user } = renderApp('/availability');

    expect(await screen.findByText('Choose a branch.')).toBeInTheDocument();
    expect(requests).toHaveLength(0);

    await user.click(screen.getByRole('combobox', { name: 'Branch' }));
    await user.click(await screen.findByTitle('AKL01 Auckland'));

    await waitFor(() => expect(router.state.location.search).toBe(`?branchId=${auckland.id}`));
    expect(await screen.findByText('1 of 3 free')).toBeInTheDocument();
  });

  it('offers the other branches of the region when nothing is free', async () => {
    server.use(signedInAs(aucklandStaff));
    serveSearch();
    const nearby: BranchAvailability[] = [
      { branchId: hamilton.id, code: 'HLZ01', name: 'Hamilton', inService: 2, free: 2 },
    ];
    const nearbyRequests = record('/api/availability/nearby', () => nearby);
    const { user } = renderApp(`/availability?branchId=${auckland.id}&${period}`);

    const row = await screen.findByRole('row', { name: /LDR-1 Compact loader/ });
    await user.click(within(row).getByRole('button', { name: 'Check nearby branches' }));

    // antd gives every generated id the same value in tests, so the dialog is found by its title.
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('LDR-1 Compact loader at nearby branches')).toBeInTheDocument();
    expect(await within(dialog).findByRole('link', { name: 'HLZ01 Hamilton' })).toHaveAttribute(
      'href',
      `/availability/timeline?branchId=${hamilton.id}&productId=51&start=2027-03-02`,
    );
    expect(within(dialog).getByText('2 of 2 free')).toBeInTheDocument();
    expect(lastQuery(nearbyRequests)).toEqual({
      productId: '51',
      branchId: String(auckland.id),
      from: '2027-03-02T08:00',
      to: '2027-03-05T12:00',
    });
  });
});

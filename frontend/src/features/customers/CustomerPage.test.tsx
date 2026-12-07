import { screen, waitFor, within } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { CreatePriceListRequest, CustomerResponse, PriceListResponse } from '../../api/model';
import {
  admin,
  aucklandStaff,
  harbour2026,
  harbourBuilders,
  north2026,
  northManager,
} from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

/**
 * GET /api/customers/42 answers with whatever `current` holds at the time, and its price lists
 * with Harbour Builders' own list.
 */
function serveHarbour(current: { customer: CustomerResponse } = { customer: harbourBuilders }) {
  server.use(
    http.get(`/api/customers/${harbourBuilders.id}`, () => HttpResponse.json(current.customer)),
    http.get('/api/price-lists', ({ request }) =>
      HttpResponse.json(
        new URL(request.url).searchParams.get('customerId') === String(harbourBuilders.id)
          ? [harbour2026]
          : [],
      ),
    ),
  );
  return current;
}

/** PUT /api/customers/42 saves what it is sent and records it with its If-Match. */
function acceptSave() {
  const saved: { body?: unknown; ifMatch?: string | null } = {};
  server.use(
    http.put(`/api/customers/${harbourBuilders.id}`, async ({ request }) => {
      saved.ifMatch = request.headers.get('If-Match');
      saved.body = await request.json();
      return HttpResponse.json({
        ...harbourBuilders,
        ...(saved.body as object),
        version: 'AAAAAAAAE9I=',
      });
    }),
  );
  return saved;
}

const discount = () => screen.getByLabelText('Discount');

/** The type is a button-style radio: its input takes no clicks, so click its label. */
async function chooseType(user: UserEvent, label: 'Walk-in' | 'Account') {
  const radio = screen.getByRole('radio', { name: label });
  const button = radio.closest('label');
  if (button === null) {
    throw new Error(`No label around the ${label} radio.`);
  }

  await user.click(button);
}

describe('customer page', () => {
  it("lists an account customer's own price lists, which staff only read", async () => {
    serveHarbour();
    server.use(signedInAs(aucklandStaff));
    renderApp(`/customers/${harbourBuilders.id}`);

    const lists = await screen.findByRole('region', { name: 'Price lists' });
    expect(await within(lists).findByRole('link', { name: 'Harbour 2026' })).toHaveAttribute(
      'href',
      '/price-lists/9',
    );
    expect(within(lists).getAllByRole('row')[1]).toHaveTextContent('Harbour 2026NZD1 Jan 202612');
    expect(screen.queryByRole('button', { name: /Start a price list/ })).not.toBeInTheDocument();
  });

  it('has no price lists for a walk-in customer', async () => {
    serveHarbour({
      customer: {
        ...harbourBuilders,
        type: 'WalkIn',
        discountPercent: 0,
        email: null,
        phone: '021 555 0100',
      },
    });
    server.use(signedInAs(admin));
    renderApp(`/customers/${harbourBuilders.id}`);

    expect(await screen.findByText('Walk-in customer')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Price lists' })).not.toBeInTheDocument();
  });

  it('lets an admin start a price list for the customer and opens it', async () => {
    serveHarbour();
    const created: PriceListResponse = {
      ...north2026,
      id: 11,
      name: 'Harbour AUD 2027',
      regionId: null,
      regionName: null,
      customerId: harbourBuilders.id,
      customerName: harbourBuilders.name,
      currency: 'AUD',
      validFrom: '2027-04-01',
      rows: north2026.rows.map((row) => ({ ...row, rates: null })),
    };
    const sent: { body?: CreatePriceListRequest } = {};
    server.use(
      signedInAs(admin),
      http.post('/api/price-lists', async ({ request }) => {
        sent.body = (await request.json()) as CreatePriceListRequest;
        return HttpResponse.json(created, { status: 201 });
      }),
      http.get('/api/price-lists/11', () => HttpResponse.json(created)),
    );
    const { user } = renderApp(`/customers/${harbourBuilders.id}`);

    await user.click(await screen.findByRole('button', { name: /Start a price list/ }));
    const dialog = await screen.findByRole('dialog', {
      name: 'New price list for Harbour Builders Ltd',
    });
    await user.click(within(dialog).getByRole('button', { name: 'Create list' }));
    expect(await within(dialog).findByText('Enter a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Choose a date.')).toBeInTheDocument();

    await user.type(within(dialog).getByLabelText('Name'), 'Harbour AUD 2027');
    await user.click(within(dialog).getByLabelText('Currency'));
    await user.click(await screen.findByTitle('AUD'));
    await user.type(within(dialog).getByLabelText('Valid from'), '2027-04-01');
    await user.click(within(dialog).getByRole('button', { name: 'Create list' }));

    expect(await screen.findByRole('heading', { name: 'Harbour AUD 2027' })).toBeInTheDocument();
    expect(sent.body).toEqual({
      name: 'Harbour AUD 2027',
      currency: 'AUD',
      validFrom: '2027-04-01',
      customerId: harbourBuilders.id,
    });
    expect(screen.getByText(/Own list of/)).toHaveTextContent(
      'Own list of Harbour Builders Ltd, AUD, valid from 1 Apr 2027',
    );
  });

  it("shows the API's refusal of a date on its field", async () => {
    serveHarbour();
    server.use(
      signedInAs(admin),
      http.post('/api/price-lists', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          validFrom: ['Another NZD list for this customer starts on this date.'],
        }),
      ),
    );
    const { user } = renderApp(`/customers/${harbourBuilders.id}`);

    await user.click(await screen.findByRole('button', { name: /Start a price list/ }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText('Name'), 'Harbour 2026 again');
    await user.type(within(dialog).getByLabelText('Valid from'), '2026-01-01');
    await user.click(within(dialog).getByRole('button', { name: 'Create list' }));

    expect(
      await within(dialog).findByText('Another NZD list for this customer starts on this date.'),
    ).toBeInTheDocument();
  });

  it('saves with the version that was loaded', async () => {
    serveHarbour();
    server.use(signedInAs(admin));
    const saved = acceptSave();
    const { user } = renderApp(`/customers/${harbourBuilders.id}`);
    const name = await screen.findByLabelText('Name');
    expect(screen.getByText('Account customer, 12.5% discount')).toBeInTheDocument();

    await user.clear(name);
    await user.type(name, 'Harbour Civil Ltd');
    await user.clear(discount());
    await user.type(discount(), '15');
    await user.type(screen.getByLabelText('Phone'), '09 555 0123');
    await user.click(screen.getByRole('switch', { name: 'Active' }));
    await user.click(screen.getByRole('button', { name: 'Save customer' }));

    expect(await screen.findByText('Customer CUS-00042 saved.')).toBeInTheDocument();
    expect(saved.ifMatch).toBe(`"${harbourBuilders.version}"`);
    expect(saved.body).toEqual({
      name: 'Harbour Civil Ltd',
      type: 'Account',
      email: harbourBuilders.email,
      phone: '09 555 0123',
      discountPercent: 15,
      isActive: false,
    });
    expect(
      await screen.findByRole('heading', { name: 'CUS-00042 Harbour Civil Ltd' }),
    ).toBeInTheDocument();
    expect(screen.getByText('Inactive', { selector: '.ant-tag' })).toBeInTheDocument();
  });

  it.each([
    ['staff', aucklandStaff],
    ['a region manager', northManager],
  ])('lets %s change a customer but not its discount', async (_, me) => {
    serveHarbour();
    server.use(signedInAs(me));
    const saved = acceptSave();
    const { user } = renderApp(`/customers/${harbourBuilders.id}`);
    const email = await screen.findByLabelText('Email');
    expect(discount()).toBeDisabled();
    expect(discount()).toHaveValue('12.5');
    expect(screen.getByText('Only an admin can change a discount.')).toBeInTheDocument();

    await user.clear(email);
    await user.type(email, 'ap@harbour-builders.example');
    await user.click(screen.getByRole('button', { name: 'Save customer' }));

    expect(await screen.findByText('Customer CUS-00042 saved.')).toBeInTheDocument();
    expect(saved.body).toMatchObject({
      email: 'ap@harbour-builders.example',
      discountPercent: 12.5,
    });
  });

  it('keeps staff from making a discounted account a walk-in', async () => {
    // No PUT handler: a request would fail the test as unhandled.
    serveHarbour();
    server.use(signedInAs(aucklandStaff));
    const { user } = renderApp(`/customers/${harbourBuilders.id}`);
    await screen.findByLabelText('Name');

    await chooseType(user, 'Walk-in');
    await user.type(screen.getByLabelText('Phone'), '021 555 0111');
    await user.click(screen.getByRole('button', { name: 'Save customer' }));

    expect(await screen.findByText('Walk-in customers have no discount.')).toBeInTheDocument();
    expect(discount()).toHaveValue('12.5');
  });

  it('reloads the customer when someone else saved it first', async () => {
    const current = serveHarbour();
    server.use(
      signedInAs(admin),
      http.put(`/api/customers/${harbourBuilders.id}`, () => {
        current.customer = { ...harbourBuilders, phone: '09 555 0999', version: 'AAAAAAAAE9M=' };
        return problem(412, 'STALE_VERSION', 'The record has changed since you loaded it.');
      }),
    );
    const { user } = renderApp(`/customers/${harbourBuilders.id}`);
    const name = await screen.findByLabelText('Name');

    await user.type(name, ' North');
    await user.click(screen.getByRole('button', { name: 'Save customer' }));

    expect(await screen.findByText('Someone else changed this customer.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByLabelText('Phone')).toHaveValue('09 555 0999'));
    expect(screen.getByLabelText('Name')).toHaveValue(harbourBuilders.name);
  });

  it('shows Not found for a customer that does not exist', async () => {
    server.use(
      signedInAs(aucklandStaff),
      http.get('/api/customers/99', () => problem(404, 'NOT_FOUND', 'The customer was not found.')),
    );
    renderApp('/customers/99');
    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });

  it('shows Not found for an address that is not a customer id', async () => {
    server.use(signedInAs(aucklandStaff));
    renderApp('/customers/CUS-00042');
    expect(await screen.findByText('Not found')).toBeInTheDocument();
  });
});

describe("customer page's online login", () => {
  const login = { email: 'accounts@harbour-builders.example', status: 'Active' } as const;

  it('says when the customer has none', async () => {
    serveHarbour();
    server.use(signedInAs(admin));
    renderApp(`/customers/${harbourBuilders.id}`);

    const section = await screen.findByRole('region', { name: 'Online login' });
    expect(section).toHaveTextContent('This customer has no login on the storefront.');
    expect(within(section).queryByRole('button')).not.toBeInTheDocument();
  });

  it('lets a region manager lock it after confirming, then unlock it', async () => {
    serveHarbour({ customer: { ...harbourBuilders, onlineLogin: login } });
    const posted: string[] = [];
    server.use(
      signedInAs(northManager),
      http.post(`/api/customers/${harbourBuilders.id}/login/:action`, ({ params }) => {
        const action = String(params.action);
        posted.push(action);
        return HttpResponse.json({
          ...harbourBuilders,
          onlineLogin: { ...login, status: action === 'lock' ? 'Locked' : 'Active' },
        });
      }),
    );
    const { user } = renderApp(`/customers/${harbourBuilders.id}`);

    const section = await screen.findByRole('region', { name: 'Online login' });
    expect(within(section).getByText('Active')).toBeInTheDocument();
    await user.click(within(section).getByRole('button', { name: 'Lock' }));
    expect(posted).toEqual([]);
    const confirm = await screen.findByRole('tooltip');
    expect(confirm).toHaveTextContent('Lock this online login?');
    await user.click(within(confirm).getByRole('button', { name: 'Lock' }));
    expect(await screen.findByText('The online login is locked.')).toBeInTheDocument();
    expect(posted).toEqual(['lock']);
    expect(within(section).getByText('Locked')).toBeInTheDocument();
    expect(section).toHaveTextContent('cannot sign in until it is unlocked');

    await user.click(within(section).getByRole('button', { name: 'Unlock' }));

    expect(await screen.findByText('The customer can sign in again.')).toBeInTheDocument();
    expect(posted).toEqual(['lock', 'unlock']);
    expect(within(section).getByText('Active')).toBeInTheDocument();
  });

  it('offers to open a closed account again', async () => {
    serveHarbour({ customer: { ...harbourBuilders, onlineLogin: { ...login, status: 'Closed' } } });
    server.use(signedInAs(admin));
    renderApp(`/customers/${harbourBuilders.id}`);

    const section = await screen.findByRole('region', { name: 'Online login' });
    expect(within(section).getByText('Closed')).toBeInTheDocument();
    expect(within(section).getByRole('button', { name: 'Open again' })).toBeInTheDocument();
  });

  it('shows staff the login without letting them lock it', async () => {
    serveHarbour({ customer: { ...harbourBuilders, onlineLogin: login } });
    server.use(signedInAs(aucklandStaff));
    renderApp(`/customers/${harbourBuilders.id}`);

    const section = await screen.findByRole('region', { name: 'Online login' });
    expect(section).toHaveTextContent('accounts@harbour-builders.example');
    expect(within(section).queryByRole('button')).not.toBeInTheDocument();
  });
});

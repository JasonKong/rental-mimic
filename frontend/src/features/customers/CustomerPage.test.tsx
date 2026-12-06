import { screen, waitFor } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { CustomerResponse } from '../../api/model';
import { admin, aucklandStaff, harbourBuilders, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

/** GET /api/customers/42 answers with whatever `current` holds at the time. */
function serveHarbour(current: { customer: CustomerResponse } = { customer: harbourBuilders }) {
  server.use(
    http.get(`/api/customers/${harbourBuilders.id}`, () => HttpResponse.json(current.customer)),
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

import { screen, waitFor } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { MeResponse } from '../../api/model';
import { admin, aucklandStaff, harbourBuilders } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

async function openForm(me: MeResponse = aucklandStaff) {
  server.use(signedInAs(me));
  const app = renderApp('/customers/new');
  await screen.findByRole('heading', { name: 'New customer' });
  return app;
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

describe('new customer form', () => {
  it('asks a walk-in for a phone number and an account for an email, and sends nothing', async () => {
    // No POST handler: a request would fail the test as unhandled.
    const { user } = await openForm();

    await user.click(screen.getByRole('button', { name: 'Add customer' }));

    expect(await screen.findByText('Enter a name.')).toBeInTheDocument();
    expect(screen.getByText('Walk-in customers need a phone number.')).toBeInTheDocument();
    expect(screen.queryByText('Account customers need an email.')).not.toBeInTheDocument();

    await chooseType(user, 'Account');

    expect(await screen.findByText('Account customers need an email.')).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.queryByText('Walk-in customers need a phone number.')).not.toBeInTheDocument(),
    );
  });

  it('checks the email, the phone and the discount', async () => {
    const { user } = await openForm(admin);
    await chooseType(user, 'Account');

    await user.type(screen.getByLabelText('Name'), '   ');
    await user.type(screen.getByLabelText('Email'), 'accounts at harbour');
    await user.type(screen.getByLabelText('Phone'), 'call us');
    await user.clear(discount());
    await user.type(discount(), '60');
    await user.click(screen.getByRole('button', { name: 'Add customer' }));

    expect(await screen.findByText('Enter a name.')).toBeInTheDocument();
    expect(
      screen.getByText('Enter an email address such as name@example.com.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Use digits, spaces and + ( ) - only.')).toBeInTheDocument();
    expect(screen.getByText('Use 0 to 50 percent, to two decimal places.')).toBeInTheDocument();

    await user.clear(discount());
    await user.type(discount(), '12.345');
    await user.click(screen.getByRole('button', { name: 'Add customer' }));
    expect(
      await screen.findByText('Use 0 to 50 percent, to two decimal places.'),
    ).toBeInTheDocument();
  });

  it('adds a walk-in for staff, who cannot give a discount, and opens it', async () => {
    let sent: unknown;
    const created = {
      ...harbourBuilders,
      id: 49,
      code: 'CUS-00049',
      name: 'Ana Lee',
      type: 'WalkIn',
      discountPercent: 0,
      email: null,
      phone: '021 555 0111',
    };
    server.use(
      http.post('/api/customers', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json(created, { status: 201 });
      }),
      http.get('/api/customers/49', () => HttpResponse.json(created)),
    );
    const { router, user } = await openForm(aucklandStaff);
    expect(discount()).toBeDisabled();
    expect(screen.getByText('Only an admin can change a discount.')).toBeInTheDocument();

    await user.type(screen.getByLabelText('Name'), ' Ana Lee ');
    await user.type(screen.getByLabelText('Email'), '   ');
    await user.type(screen.getByLabelText('Phone'), ' 021 555 0111 ');
    await user.click(screen.getByRole('button', { name: 'Add customer' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/customers/49'));
    expect(sent).toEqual({
      name: ' Ana Lee ',
      type: 'WalkIn',
      email: null,
      phone: '021 555 0111',
      discountPercent: 0,
    });
    expect(await screen.findByText('Customer CUS-00049 added.')).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: 'CUS-00049 Ana Lee' })).toBeInTheDocument();
  });

  it('lets an admin give an account customer a discount', async () => {
    let sent: unknown;
    server.use(
      http.post('/api/customers', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json(harbourBuilders, { status: 201 });
      }),
      http.get(`/api/customers/${harbourBuilders.id}`, () => HttpResponse.json(harbourBuilders)),
    );
    const { router, user } = await openForm(admin);
    expect(discount()).toBeDisabled();
    await chooseType(user, 'Account');
    expect(discount()).toBeEnabled();

    await user.type(screen.getByLabelText('Name'), harbourBuilders.name);
    await user.type(screen.getByLabelText('Email'), harbourBuilders.email ?? '');
    await user.clear(discount());
    await user.type(discount(), '12.5');
    await user.click(screen.getByRole('button', { name: 'Add customer' }));

    await waitFor(() =>
      expect(router.state.location.pathname).toBe(`/customers/${harbourBuilders.id}`),
    );
    expect(sent).toEqual({
      name: harbourBuilders.name,
      type: 'Account',
      email: harbourBuilders.email,
      phone: null,
      discountPercent: 12.5,
    });
  });

  it('clears the discount when an admin turns an account into a walk-in', async () => {
    const { user } = await openForm(admin);
    await chooseType(user, 'Account');
    await user.clear(discount());
    await user.type(discount(), '10');

    await chooseType(user, 'Walk-in');

    expect(discount()).toHaveValue('0');
    expect(discount()).toBeDisabled();
  });

  it("puts the API's field errors on the fields and the rest in a notification", async () => {
    server.use(
      http.post('/api/customers', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          email: ['Enter an email address such as name@example.com.'],
          somethingElse: ['A rule the form does not know.'],
        }),
      ),
    );
    const { user } = await openForm(aucklandStaff);
    await chooseType(user, 'Account');
    await user.type(screen.getByLabelText('Name'), 'Ridge Farms');
    await user.type(screen.getByLabelText('Email'), 'ops@ridge.example');

    await user.click(screen.getByRole('button', { name: 'Add customer' }));

    expect(
      await screen.findByText('Enter an email address such as name@example.com.'),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Email')).toHaveAttribute('aria-invalid', 'true');
    expect(await screen.findByText('Some values were not accepted.')).toBeInTheDocument();
    expect(screen.getByText('A rule the form does not know.')).toBeInTheDocument();
  });
});

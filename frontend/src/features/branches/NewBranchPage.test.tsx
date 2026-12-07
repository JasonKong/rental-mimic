import { screen, waitFor } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { CreateBranchRequest } from '../../api/model';
import { admin, auckland, australia, north, northManager } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';

const newBranch: CreateBranchRequest = {
  code: 'TAU01',
  name: 'Tauranga',
  slug: 'tauranga-central',
  regionId: north.id,
  timeZoneId: 'Pacific/Auckland',
  addressLine: '5 Sample Street',
  city: 'Tauranga',
  postcode: '3110',
  phone: '07 000 0000',
};

async function openForm() {
  server.use(
    signedInAs(admin),
    http.get('/api/regions', () => HttpResponse.json([north, australia])),
  );
  const app = renderApp('/branches/new');
  await screen.findByRole('heading', { name: 'New branch' });
  return app;
}

async function choose(user: UserEvent, field: string, option: string, search?: string) {
  await user.click(screen.getByLabelText(field));
  if (search) {
    await user.type(screen.getByLabelText(field), search);
  }

  await user.click(await screen.findByTitle(option));
}

async function fillIn(user: UserEvent, branch: CreateBranchRequest) {
  await user.type(screen.getByLabelText('Code'), branch.code.toLowerCase());
  await user.type(screen.getByLabelText('Name'), branch.name);
  await choose(user, 'Region', north.name);
  await choose(user, 'Time zone', branch.timeZoneId, 'Pacific/Auck');
  await user.type(screen.getByLabelText('Street address'), branch.addressLine);
  await user.type(screen.getByLabelText('City'), branch.city);
  await user.type(screen.getByLabelText('Postcode'), branch.postcode);
  await user.type(screen.getByLabelText('Phone'), branch.phone);
  if (branch.slug) {
    await user.type(screen.getByLabelText('Slug'), branch.slug);
  }
}

describe('new branch form', () => {
  it('shows what is missing and sends nothing', async () => {
    // No POST handler: a request would fail the test as unhandled.
    const { user } = await openForm();

    await user.click(screen.getByRole('button', { name: 'Create branch' }));

    for (const message of [
      'Use three capital letters and two digits, such as AKL01.',
      'Enter a name.',
      'Choose a region.',
      'Choose a time zone such as Pacific/Auckland.',
      'Enter the street address.',
      'Enter the city.',
      'Enter the postcode.',
      'Enter a phone number.',
    ]) {
      expect(await screen.findByText(message)).toBeInTheDocument();
    }
  });

  it('checks the code and phone formats', async () => {
    const { user } = await openForm();

    await user.type(screen.getByLabelText('Code'), 'ak1');
    await user.type(screen.getByLabelText('Phone'), 'call us');
    await user.type(screen.getByLabelText('Name'), '   ');
    await user.click(screen.getByRole('button', { name: 'Create branch' }));

    expect(screen.getByLabelText('Code')).toHaveValue('AK1');
    expect(
      await screen.findByText('Use three capital letters and two digits, such as AKL01.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Use digits, spaces and + ( ) - only.')).toBeInTheDocument();
    expect(screen.getByText('Enter a name.')).toBeInTheDocument();
  });

  it("puts the API's field errors on the fields and the rest in a notification", async () => {
    server.use(
      http.post('/api/branches', () =>
        problem(400, 'VALIDATION_FAILED', 'One or more fields are invalid.', {
          code: ['Branch code TAU01 is already used.'],
          timeZoneId: ['Choose a time zone such as Pacific/Auckland.'],
          somethingElse: ['A rule the form does not know.'],
        }),
      ),
    );
    const { user } = await openForm();
    await fillIn(user, newBranch);

    await user.click(screen.getByRole('button', { name: 'Create branch' }));

    expect(await screen.findByText('Branch code TAU01 is already used.')).toBeInTheDocument();
    expect(screen.getByLabelText('Code')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByLabelText('Time zone')).toHaveAttribute('aria-invalid', 'true');
    expect(await screen.findByText('Some values were not accepted.')).toBeInTheDocument();
    expect(screen.getByText('A rule the form does not know.')).toBeInTheDocument();
  });

  it('creates the branch and opens it', async () => {
    let sent: unknown;
    const created = { ...auckland, ...newBranch, id: 12 };
    server.use(
      http.post('/api/branches', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json(created, { status: 201 });
      }),
      http.get('/api/branches/12', () => HttpResponse.json(created)),
    );
    const { router, user } = await openForm();
    await fillIn(user, newBranch);

    await user.click(screen.getByRole('button', { name: 'Create branch' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/branches/12'));
    expect(sent).toEqual(newBranch);
    expect(await screen.findByText('Branch TAU01 created.')).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: 'TAU01 Tauranga' })).toBeInTheDocument();
  });

  it('is for admins only', async () => {
    server.use(signedInAs(northManager));
    renderApp('/branches/new');
    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });
});

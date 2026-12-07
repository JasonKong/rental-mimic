import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type { AuditEntryResponse } from '../../api/model';
import { admin, aucklandStaff } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { server, signedInAs } from '../../test/server';
import { samStaff, userSummaryOf } from '../users/userTestData';

const entries: AuditEntryResponse[] = [
  {
    id: 12,
    at: '2027-03-01T21:05:00Z',
    kind: 'UserDisabled',
    actorUserId: admin.id,
    actorName: admin.displayName,
    subjectUserId: samStaff.id,
    subjectName: samStaff.displayName,
    email: null,
    details: 'Disabled Sam Staff.',
    ipAddress: '10.0.0.7',
  },
  {
    id: 11,
    at: '2027-03-01T21:00:00Z',
    kind: 'SignInFailed',
    actorUserId: null,
    actorName: null,
    subjectUserId: null,
    subjectName: null,
    email: 'nobody@example.test',
    details: 'Sign-in failed.',
    ipAddress: '10.0.0.9',
  },
];

/** GET /api/audit answers with the entries and records the query string of every request. */
function serveAudit() {
  const requests: URLSearchParams[] = [];
  server.use(
    http.get('/api/audit', ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.push(params);
      return HttpResponse.json({ items: entries, page: 1, pageSize: 20, total: 2 });
    }),
    http.get('/api/users', () =>
      HttpResponse.json({ items: [userSummaryOf(samStaff)], page: 1, pageSize: 20, total: 1 }),
    ),
    http.get(`/api/users/${samStaff.id}`, () => HttpResponse.json(samStaff)),
  );
  return requests;
}

const lastQuery = (requests: URLSearchParams[]) => Object.fromEntries(requests.at(-1) ?? []);

describe('audit log', () => {
  it("asks for the browser's days as instants and shows who did what to whom", async () => {
    server.use(signedInAs(admin));
    const requests = serveAudit();

    renderApp(`/audit?userId=${samStaff.id}&kind=UserDisabled&from=2027-03-01&to=2027-03-02`);

    expect(await screen.findByText('Disabled Sam Staff.')).toBeInTheDocument();
    expect(lastQuery(requests)).toEqual({
      userId: String(samStaff.id),
      kind: 'UserDisabled',
      from: new Date('2027-03-01T00:00:00').toISOString(),
      to: new Date('2027-03-03T00:00:00').toISOString(),
      page: '1',
      pageSize: '20',
    });
    const [, disabled, failed] = screen.getAllByRole('row') as [
      HTMLElement,
      HTMLElement,
      HTMLElement,
    ];
    expect(within(disabled).getByRole('link', { name: admin.displayName })).toHaveAttribute(
      'href',
      `/users/${admin.id}`,
    );
    expect(within(disabled).getByRole('link', { name: samStaff.displayName })).toHaveAttribute(
      'href',
      `/users/${samStaff.id}`,
    );
    expect(disabled).toHaveTextContent('User disabled');
    expect(disabled).toHaveTextContent('Disabled Sam Staff.Address: 10.0.0.7');
    expect(failed).toHaveTextContent(
      'Sign-in failedSign-in failed.Email typed: nobody@example.test · Address: 10.0.0.9',
    );
    expect(within(failed).queryByRole('link')).not.toBeInTheDocument();
    expect(
      await screen.findByText(`${samStaff.displayName} (${samStaff.email})`),
    ).toBeInTheDocument();
  });

  it('filters by kind through the URL, from page 1', async () => {
    server.use(signedInAs(admin));
    const requests = serveAudit();
    const { router, user } = renderApp('/audit?page=2');
    await screen.findByText('Disabled Sam Staff.');

    await user.click(screen.getByRole('combobox', { name: 'Kind' }));
    // The list is virtual: jsdom shows only its first options.
    await user.click(await screen.findByTitle('User enabled'));

    await waitFor(() => expect(router.state.location.search).toBe('?kind=UserEnabled'));
    await waitFor(() =>
      expect(lastQuery(requests)).toEqual({ kind: 'UserEnabled', page: '1', pageSize: '20' }),
    );
  });

  it('is for admins only', async () => {
    server.use(signedInAs(aucklandStaff));
    serveAudit();

    renderApp('/audit');

    expect(await screen.findByText('Not allowed')).toBeInTheDocument();
  });
});

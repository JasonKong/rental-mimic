import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import type {
  CreditNoteResponse,
  CreditNotesResponse,
  DebitNoteResponse,
  InvoiceResponse,
} from '../../api/model';
import { aucklandStaff } from '../../test/fixtures';
import { renderApp } from '../../test/renderApp';
import { problem, server, signedInAs } from '../../test/server';
import { nzd, owingSettlement, returnedOrder } from './orderTestData';

const invoice: InvoiceResponse = {
  number: 'AKL-INV-000007',
  orderNumber: 'AKL01-000123',
  issuedAt: '2027-03-05T10:00:00+13:00',
  customerCode: 'C-0005',
  customerName: 'Totara Earthworks',
  branchCode: 'AKL01',
  branchName: 'Auckland',
  currency: 'NZD',
  taxRate: 0.15,
  lines: [],
  charges: [],
  gross: nzd('540.00'),
  discount: nzd('0.00'),
  subtotal: nzd('540.00'),
  hireTax: nzd('81.00'),
  chargesNet: nzd('100.00'),
  chargesTax: nzd('15.00'),
  total: nzd('736.00'),
  depositApplied: nzd('0.00'),
  paidAtBranch: nzd('736.00'),
  refundedAtBranch: nzd('0.00'),
  writtenOff: nzd('0.00'),
  writeOffReason: null,
};

const note: CreditNoteResponse = {
  id: 9,
  number: 'AKL-CN-000001',
  invoiceNumber: invoice.number,
  orderNumber: invoice.orderNumber,
  issuedAt: '2027-03-09T09:00:00+13:00',
  issuedByName: 'North Manager',
  reason: 'Cleaning was not needed',
  customerCode: invoice.customerCode,
  customerName: invoice.customerName,
  branchCode: 'AKL01',
  branchName: 'Auckland',
  taxRate: 0.15,
  lines: [{ kind: 'Charge', index: 0, description: 'Cleaning: Mud', net: nzd('100.00') }],
  hireNet: nzd('0.00'),
  hireTax: nzd('0.00'),
  chargesNet: nzd('100.00'),
  chargesTax: nzd('15.00'),
  total: nzd('115.00'),
  reversedByNumber: null,
};

const notes: CreditNotesResponse = {
  notes: [note],
  lines: [
    {
      kind: 'Hire',
      index: 0,
      description: 'Mini excavator',
      net: nzd('540.00'),
      credited: nzd('0.00'),
      remaining: nzd('540.00'),
    },
    {
      kind: 'Charge',
      index: 0,
      description: 'Cleaning: Mud',
      net: nzd('100.00'),
      credited: nzd('100.00'),
      remaining: nzd('0.00'),
    },
  ],
  canIssue: true,
  reversibleId: null,
  version: 'v1',
};

function serve(answer: CreditNotesResponse = notes) {
  server.use(
    signedInAs(aucklandStaff),
    http.get('/api/orders/500/invoice', () => HttpResponse.json(invoice)),
    http.get('/api/orders/500/credit-notes', () => HttpResponse.json(answer)),
    http.get('/api/orders/500/debit-notes', () =>
      HttpResponse.json({ notes: [], canIssue: false, version: 'v1' }),
    ),
  );
}

describe('Credit notes', () => {
  it('lists them on the invoice with a link to each', async () => {
    serve({ ...notes, canIssue: false });
    renderApp('/orders/500/invoice');

    const section = await screen.findByRole('region', { name: 'Credit notes' });
    expect(within(section).getByRole('link', { name: 'AKL-CN-000001' })).toHaveAttribute(
      'href',
      '/orders/500/credit-notes/9',
    );
    expect(within(section).getByText('NZD 115.00')).toBeInTheDocument();
    expect(
      within(section).queryByRole('button', { name: 'Issue credit note' }),
    ).not.toBeInTheDocument();
  });

  it('issues one for the lines that have an amount, and shows a refused amount on its line', async () => {
    serve();
    const sent: { body?: unknown; ifMatch?: string | null }[] = [];
    server.use(
      http.post('/api/orders/500/credit-notes', async ({ request }) => {
        sent.push({ ifMatch: request.headers.get('If-Match'), body: await request.json() });
        return sent.length === 1
          ? problem(400, 'VALIDATION_FAILED', 'Some values are not valid.', {
              'lines[0].amount': ['Only 540.00 is left.'],
            })
          : HttpResponse.json({ ...owingSettlement, status: 'Closed' });
      }),
    );
    const { user } = renderApp('/orders/500/invoice');

    await user.click(await screen.findByRole('button', { name: 'Issue credit note' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText(/Mini excavator/), '900');
    await user.type(within(dialog).getByLabelText('Reason'), 'Late delivery');
    await user.click(within(dialog).getByRole('button', { name: 'Issue credit note' }));
    expect(await within(dialog).findByText('Only 540.00 is left.')).toBeInTheDocument();

    await user.clear(within(dialog).getByLabelText(/Mini excavator/));
    await user.type(within(dialog).getByLabelText(/Mini excavator/), '40');
    await user.click(within(dialog).getByRole('button', { name: 'Issue credit note' }));

    expect(await screen.findByText('Credit note issued.')).toBeInTheDocument();
    expect(sent[1]).toEqual({
      ifMatch: '"v1"',
      body: { reason: 'Late delivery', lines: [{ kind: 'Hire', index: 0, amount: 40 }] },
    });
  });

  it('prints one', async () => {
    serve();
    renderApp('/orders/500/credit-notes/9');

    const article = await screen.findByRole('article', { name: 'Credit note AKL-CN-000001' });
    expect(within(article).getByText('Cleaning was not needed')).toBeInTheDocument();
    expect(within(article).getByText('Cleaning: Mud')).toBeInTheDocument();
    expect(within(article).getByRole('button', { name: 'Print' })).toBeInTheDocument();
  });

  it('takes back the latest one with a reason', async () => {
    serve({ ...notes, reversibleId: note.id });
    let sent: unknown;
    server.use(
      http.post('/api/orders/500/credit-notes/9/reversal', async ({ request }) => {
        sent = { ifMatch: request.headers.get('If-Match'), body: await request.json() };
        return HttpResponse.json({ ...owingSettlement, status: 'Closed' });
      }),
    );
    const { user } = renderApp('/orders/500/invoice');

    await user.click(await screen.findByRole('button', { name: 'Take back' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText('Reason'), 'Credited in error');
    await user.click(within(dialog).getByRole('button', { name: 'Take it back' }));

    expect(await screen.findByText('Credit note taken back.')).toBeInTheDocument();
    expect(sent).toEqual({ ifMatch: '"v1"', body: { reason: 'Credited in error' } });
  });
});

describe('Debit notes', () => {
  const debit: DebitNoteResponse = {
    id: 4,
    number: 'AKL-DN-000001',
    invoiceNumber: invoice.number,
    orderNumber: invoice.orderNumber,
    issuedAt: '2027-03-10T09:00:00+13:00',
    issuedByName: 'North Manager',
    reason: 'Found after closing',
    reversesNumber: null,
    customerCode: invoice.customerCode,
    customerName: invoice.customerName,
    branchCode: 'AKL01',
    branchName: 'Auckland',
    taxRate: 0.15,
    lines: [
      {
        type: 'Damage',
        description: 'Bent boom',
        assetId: 1,
        assetTag: 'EXC-0001',
        net: nzd('40.00'),
      },
    ],
    hireNet: nzd('0.00'),
    hireTax: nzd('0.00'),
    chargesNet: nzd('40.00'),
    chargesTax: nzd('6.00'),
    total: nzd('46.00'),
  };

  function serveDebits() {
    serve();
    server.use(
      http.get('/api/orders/500/debit-notes', () =>
        HttpResponse.json({ notes: [debit], canIssue: true, version: 'v2' }),
      ),
    );
  }

  it('issues one, and lists it with a link', async () => {
    serveDebits();
    let sent: unknown;
    server.use(
      http.get('/api/orders/500', () => HttpResponse.json(returnedOrder)),
      http.post('/api/orders/500/debit-notes', async ({ request }) => {
        sent = { ifMatch: request.headers.get('If-Match'), body: await request.json() };
        return HttpResponse.json({ ...owingSettlement, status: 'Closed' });
      }),
    );
    const { user } = renderApp('/orders/500/invoice');

    const section = await screen.findByRole('region', { name: 'Debit notes' });
    expect(within(section).getByRole('link', { name: 'AKL-DN-000001' })).toHaveAttribute(
      'href',
      '/orders/500/debit-notes/4',
    );
    await user.click(within(section).getByRole('button', { name: 'Issue debit note' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText('What it is for'), 'Late cleaning');
    await user.type(within(dialog).getByLabelText('Amount before tax'), '25');
    await user.type(within(dialog).getByLabelText('Reason'), 'Missed');
    await user.click(within(dialog).getByRole('button', { name: 'Issue debit note' }));

    expect(await screen.findByText('Debit note issued.')).toBeInTheDocument();
    expect(sent).toEqual({
      ifMatch: '"v2"',
      body: {
        reason: 'Missed',
        lines: [{ type: 'Damage', description: 'Late cleaning', amount: 25, assetId: null }],
      },
    });
  });

  it('prints one', async () => {
    serveDebits();
    renderApp('/orders/500/debit-notes/4');

    const article = await screen.findByRole('article', { name: 'Debit note AKL-DN-000001' });
    expect(within(article).getByText('Bent boom (EXC-0001)')).toBeInTheDocument();
  });
});

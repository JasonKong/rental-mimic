import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  cancelShopOrder,
  getShopOrder,
  getShopOrderCreditNotes,
  getShopOrderDebitNotes,
  getShopOrderInvoice,
  listShopOrders,
  payShopOrderDeposit,
} from '@/api/endpoints';
import type {
  DepositResponse,
  CreditNoteResponse,
  DebitNoteResponse,
  InvoiceResponse,
  ShopOrderResponse,
  ShopOrderSummary,
} from '@/api/model';
import { leaveFor } from '@/lib/deposits';
import { CreditNotePanel } from './CreditNotePanel';
import { DebitNotePanel } from './DebitNotePanel';
import { InvoicePanel } from './InvoicePanel';
import { OrderList } from './OrderList';
import { confirmEvery, OrderPanel } from './OrderPanel';

const router = { replace: vi.fn(), push: vi.fn(), refresh: vi.fn() };
vi.mock('next/navigation', () => ({ useRouter: () => router, usePathname: () => '/account' }));
vi.mock('@/api/endpoints', () => ({
  listShopOrders: vi.fn(),
  getShopOrder: vi.fn(),
  getShopOrderCreditNotes: vi.fn(),
  getShopOrderDebitNotes: vi.fn(),
  getShopOrderInvoice: vi.fn(),
  cancelShopOrder: vi.fn(),
  payShopOrderDeposit: vi.fn(),
}));
vi.mock('@/lib/deposits', async (original) => ({
  ...(await original<typeof import('@/lib/deposits')>()),
  leaveFor: vi.fn(),
}));

const nzd = (amount: string) => ({ amount, currency: 'NZD' as const });
const summary = (number: string, pickupAt: string): ShopOrderSummary => ({
  number,
  status: 'Reserved',
  branch: { slug: 'auckland', name: 'Auckland' },
  pickupAt,
  returnAt: '2027-03-05T17:00:00+13:00',
  units: 2,
  total: nzd('543.38'),
  deposit: null,
});
const order: ShopOrderResponse = {
  number: 'AKL01-000042',
  status: 'Reserved',
  branch: {
    slug: 'auckland',
    name: 'Auckland',
    addressLine: '1 Made-up Road',
    city: 'Auckland',
    postcode: '1010',
    phone: '09 000 0000',
  },
  pickupAt: '2027-03-04T08:00:00+13:00',
  returnAt: '2027-03-05T17:00:00+13:00',
  lines: [
    {
      product: 'mini-excavator',
      name: 'Mini excavator',
      quantity: 1,
      isHalfDay: false,
      chargeableDays: 2,
      gross: nzd('360.00'),
      discount: nzd('45.00'),
      net: nzd('315.00'),
    },
  ],
  discountPercent: 12.5,
  gross: nzd('360.00'),
  discount: nzd('45.00'),
  subtotal: nzd('315.00'),
  taxRate: 0.15,
  tax: nzd('47.25'),
  total: nzd('362.25'),
  canCancel: true,
  cancelUntil: '2027-03-03T08:00:00+13:00',
  cancelReason: null,
  deposit: null,
  settlement: null,
  version: 'v1',
};

/** A response as the generated client gives it. */
const answer = (status: number, data: unknown = {}) =>
  ({ status, headers: new Headers(), data }) as never;

beforeEach(() => {
  vi.clearAllMocks();
  // An invoiced order reads both kinds of note; a test says which has any.
  vi.mocked(getShopOrderCreditNotes).mockResolvedValue(answer(200, []));
  vi.mocked(getShopOrderDebitNotes).mockResolvedValue(answer(200, []));
});

describe('OrderList', () => {
  it("lists the customer's orders as the API gives them, newest pickup first", async () => {
    vi.mocked(listShopOrders).mockResolvedValue(
      answer(200, [
        summary('AKL01-000043', '2027-03-04T08:00:00+13:00'),
        summary('AKL01-000042', '2027-03-02T08:00:00+13:00'),
      ]),
    );
    render(<OrderList />);

    const rows = (await screen.findAllByRole('row')).slice(1);
    expect(rows.map((row) => within(row).getByRole('link').textContent)).toEqual([
      'AKL01-000043',
      'AKL01-000042',
    ]);
    expect(within(rows[0]!).getByRole('link')).toHaveAttribute(
      'href',
      '/account/orders/AKL01-000043',
    );
    expect(rows[0]).toHaveTextContent('Reserved');
    expect(rows[0]).toHaveTextContent('Thursday, 4 March 2027, 8:00 am');
    expect(rows[0]).toHaveTextContent('$543.38');
  });

  it('says when there are no orders yet', async () => {
    vi.mocked(listShopOrders).mockResolvedValue(answer(200, []));
    render(<OrderList />);

    expect(await screen.findByText(/You have no orders yet/)).toBeInTheDocument();
  });

  it('sends a signed-out visitor to sign in and back', async () => {
    vi.mocked(listShopOrders).mockResolvedValue(answer(401));
    render(<OrderList />);

    await vi.waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith('/account/sign-in?next=%2Faccount%2Forders'),
    );
  });
});

describe('OrderPanel', () => {
  it('shows the order, its branch, times, lines and totals, and that it was just placed', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(answer(200, order));
    render(<OrderPanel number="AKL01-000042" placed />);

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Order AKL01-000042' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('Your order is placed');
    expect(screen.getByRole('link', { name: '09 000 0000' })).toHaveAttribute(
      'href',
      'tel:090000000',
    );
    expect(screen.getByText('Pickup').nextElementSibling).toHaveTextContent(
      'Thursday, 4 March 2027, 8:00 am',
    );
    expect(screen.getByRole('row', { name: /Mini excavator/ })).toHaveTextContent(
      'Mini excavator12 days$315.00',
    );
    expect(screen.getByText('Total, paid at the branch').nextElementSibling).toHaveTextContent(
      '$362.25',
    );
  });

  it('shows what a closed order came to, with its charge and a link to the invoice', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(
      answer(200, {
        ...order,
        status: 'Closed',
        settlement: {
          charges: [
            {
              type: 'Damage',
              description: 'Bent bucket teeth',
              net: nzd('100.00'),
              tax: nzd('15.00'),
              total: nzd('115.00'),
            },
          ],
          chargesTotal: nzd('115.00'),
          depositPaid: nzd('50.00'),
          paidAtBranch: nzd('427.25'),
          refundedAtBranch: nzd('0.00'),
          balance: nzd('0.00'),
          credited: nzd('0.00'),
          writtenOff: nzd('0.00'),
          debited: nzd('0.00'),
          invoiceNumber: 'AKL-INV-000007',
        },
      }),
    );
    render(<OrderPanel number="AKL01-000042" placed={false} />);

    const section = within(await screen.findByRole('region', { name: 'What it came to' }));
    expect(section.getByRole('row', { name: /Bent bucket teeth/ })).toHaveTextContent('$115.00');
    expect(section.getByText('Balance').nextElementSibling).toHaveTextContent('Nothing owing');
    expect(section.getByRole('link', { name: 'Invoice AKL-INV-000007' })).toHaveAttribute(
      'href',
      '/account/orders/AKL01-000042/invoice',
    );
  });

  const creditNote: CreditNoteResponse = {
    id: 9,
    number: 'AKL-CN-000001',
    invoiceNumber: 'AKL-INV-000007',
    orderNumber: 'AKL01-000042',
    issuedAt: '2027-03-09T09:00:00+13:00',
    issuedByName: null,
    reason: 'The damage was fair wear',
    customerCode: 'C-0005',
    customerName: 'Ana Lee',
    branchCode: 'AKL01',
    branchName: 'Auckland',
    taxRate: 0.15,
    lines: [{ kind: 'Charge', index: 0, description: 'Damage: Bent teeth', net: nzd('100.00') }],
    hireNet: nzd('0.00'),
    hireTax: nzd('0.00'),
    chargesNet: nzd('100.00'),
    chargesTax: nzd('15.00'),
    total: nzd('115.00'),
    reversedByNumber: null,
  };

  it('lists the credit notes of a closed order, and what we owe', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(
      answer(200, {
        ...order,
        status: 'Closed',
        settlement: {
          charges: [],
          chargesTotal: nzd('115.00'),
          depositPaid: nzd('0.00'),
          paidAtBranch: nzd('658.38'),
          refundedAtBranch: nzd('0.00'),
          balance: nzd('-115.00'),
          credited: nzd('115.00'),
          writtenOff: nzd('0.00'),
          debited: nzd('0.00'),
          invoiceNumber: 'AKL-INV-000007',
        },
      }),
    );
    vi.mocked(getShopOrderCreditNotes).mockResolvedValue(answer(200, [creditNote]));
    render(<OrderPanel number="AKL01-000042" placed={false} />);

    const section = within(await screen.findByRole('region', { name: 'What it came to' }));
    expect(section.getByText('We owe you').nextElementSibling).toHaveTextContent('$115.00');
    expect(await section.findByRole('link', { name: 'Credit note AKL-CN-000001' })).toHaveAttribute(
      'href',
      '/account/orders/AKL01-000042/credit-notes/9',
    );
  });

  it('prints one credit note, and says when there is no such note', async () => {
    vi.mocked(getShopOrderCreditNotes).mockResolvedValue(answer(200, [creditNote]));
    const { unmount } = render(<CreditNotePanel number="AKL01-000042" noteId="9" />);
    const article = within(
      await screen.findByRole('article', { name: 'Credit note AKL-CN-000001' }),
    );
    expect(article.getByText('The damage was fair wear')).toBeInTheDocument();
    expect(article.getByText('Total credited').nextElementSibling).toHaveTextContent('$115.00');
    expect(article.getByRole('button', { name: 'Print' })).toBeInTheDocument();
    unmount();

    render(<CreditNotePanel number="AKL01-000042" noteId="10" />);
    expect(
      await screen.findByRole('heading', { name: 'Credit note not found' }),
    ).toBeInTheDocument();
  });

  it('links the debit notes of an invoiced order, and prints one', async () => {
    const debitNote: DebitNoteResponse = {
      ...creditNote,
      id: 4,
      number: 'AKL-DN-000001',
      reason: 'Found after closing',
      reversesNumber: null,
      lines: [
        {
          type: 'Damage',
          description: 'Bent boom',
          assetId: null,
          assetTag: null,
          net: nzd('40.00'),
        },
      ],
      total: nzd('46.00'),
    };
    vi.mocked(getShopOrderDebitNotes).mockResolvedValue(answer(200, [debitNote]));
    render(<DebitNotePanel number="AKL01-000042" noteId="4" />);

    const article = within(
      await screen.findByRole('article', { name: 'Debit note AKL-DN-000001' }),
    );
    expect(article.getByText('Bent boom')).toBeInTheDocument();
    expect(article.getByText('Total added').nextElementSibling).toHaveTextContent('$46.00');
  });

  it('cancels after asking, with the version and a key, and then says so', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(answer(200, order));
    vi.mocked(cancelShopOrder).mockResolvedValue(
      answer(200, { ...order, status: 'Cancelled', canCancel: false, version: 'v2' }),
    );
    render(<OrderPanel number="AKL01-000042" placed={false} />);
    expect(
      await screen.findByText(
        'You can cancel this order online until Wednesday, 3 March 2027, 8:00 am, 24 hours before the pickup.',
      ),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Cancel this order' }));
    const question = screen.getByRole('group', { name: /Cancel order AKL01-000042\?/ });
    expect(question).toHaveFocus();
    expect(cancelShopOrder).not.toHaveBeenCalled();
    await userEvent.click(within(question).getByRole('button', { name: 'Yes, cancel it' }));

    const [number, options] = vi.mocked(cancelShopOrder).mock.calls[0]!;
    expect(number).toBe('AKL01-000042');
    expect(options?.headers).toMatchObject({ 'If-Match': '"v1"' });
    expect((options?.headers as Record<string, string>)['Idempotency-Key']).toBeTruthy();
    expect(await screen.findByRole('status')).toHaveTextContent('Your order is cancelled.');
    expect(screen.getByText('Cancelled')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Cancelling' })).not.toBeInTheDocument();
  });

  it('keeps the order when the customer says so', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(answer(200, order));
    render(<OrderPanel number="AKL01-000042" placed={false} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Cancel this order' }));
    await userEvent.click(screen.getByRole('button', { name: 'Keep my order' }));

    expect(screen.getByRole('button', { name: 'Cancel this order' })).toBeInTheDocument();
    expect(cancelShopOrder).not.toHaveBeenCalled();
  });

  it('shows why an order cannot be cancelled, and no button', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(
      answer(200, {
        ...order,
        canCancel: false,
        cancelReason:
          'It is less than 24 hours before the pickup. Call the branch to cancel or change it.',
      }),
    );
    render(<OrderPanel number="AKL01-000042" placed={false} />);

    const section = (await screen.findByRole('heading', { name: 'Cancelling' })).parentElement!;
    expect(section).toHaveTextContent(
      'It is less than 24 hours before the pickup. Call the branch to cancel or change it. Phone 09 000 0000.',
    );
    expect(within(section).queryByRole('button')).not.toBeInTheDocument();
  });

  it('says why a cancel was refused, and shows the order as it is now', async () => {
    vi.mocked(getShopOrder)
      .mockResolvedValueOnce(answer(200, order))
      .mockResolvedValueOnce(
        answer(200, { ...order, canCancel: false, cancelReason: 'Too late now.' }),
      );
    vi.mocked(cancelShopOrder).mockResolvedValue(
      answer(409, {
        code: 'INVALID_TRANSITION',
        detail:
          'It is less than 24 hours before the pickup. Call the branch to cancel or change it.',
      }),
    );
    render(<OrderPanel number="AKL01-000042" placed={false} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Cancel this order' }));
    await userEvent.click(screen.getByRole('button', { name: 'Yes, cancel it' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('less than 24 hours');
    expect(screen.getByText(/Too late now\./)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel this order' })).not.toBeInTheDocument();
  });

  it('is not found for an order the customer does not have, or a number that is no order', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(answer(404));
    const { unmount } = render(<OrderPanel number="AKL01-999999" placed={false} />);
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Order not found' }),
    ).toBeInTheDocument();
    unmount();

    render(<OrderPanel number="..%2Fcart" placed={false} />);

    expect(screen.getByRole('heading', { level: 1, name: 'Order not found' })).toBeInTheDocument();
    expect(getShopOrder).toHaveBeenCalledTimes(1);
  });
});

describe('OrderPanel with a deposit (M14)', () => {
  const deposit: DepositResponse = {
    amount: nzd('72.45'),
    status: 'Pending',
    payBy: '2027-03-01T22:30:00+13:00',
    paidAt: null,
    refundedAt: null,
    checkoutUrl: 'https://checkout.example/cs_test_1',
    payAtBranch: nzd('289.80'),
  };
  const withDeposit = (changes: Partial<DepositResponse> = {}): ShopOrderResponse => ({
    ...order,
    deposit: { ...deposit, ...changes },
  });

  beforeEach(() => {
    // The browser's clock at 10:00 pm in Auckland, before the deposit's time.
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2027-03-01T09:00:00Z') });
  });

  afterEach(() => vi.useRealTimers());

  it("shows the deposit and what is left for the branch, and pays it on the provider's page", async () => {
    vi.mocked(getShopOrder).mockResolvedValue(answer(200, withDeposit()));
    vi.mocked(payShopOrderDeposit).mockResolvedValue(answer(200, deposit));
    render(<OrderPanel number="AKL01-000042" placed={false} />);

    const section = within(await screen.findByRole('region', { name: 'Deposit' }));
    expect(section.getByText('Status').nextElementSibling).toHaveTextContent('Waiting to be paid');
    expect(
      section.getByText(/pay the deposit by Monday, 1 March 2027, 10:30 pm/),
    ).toBeInTheDocument();
    expect(screen.getByText('Deposit, paid online').nextElementSibling).toHaveTextContent(
      '−$72.45',
    );
    expect(screen.getByText('Left to pay at the branch').nextElementSibling).toHaveTextContent(
      '$289.80',
    );
    expect(screen.queryByText('Total, paid at the branch')).not.toBeInTheDocument();

    await userEvent.click(section.getByRole('button', { name: 'Pay the deposit' }));

    expect(payShopOrderDeposit).toHaveBeenCalledWith('AKL01-000042');
    expect(leaveFor).toHaveBeenCalledWith('https://checkout.example/cs_test_1');
  });

  it('says when the payment provider cannot be reached', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(answer(200, withDeposit({ checkoutUrl: null })));
    vi.mocked(payShopOrderDeposit).mockResolvedValue(answer(503, { code: 'PAYMENT_UNAVAILABLE' }));
    render(<OrderPanel number="AKL01-000042" placed />);

    await userEvent.click(await screen.findByRole('button', { name: 'Pay the deposit' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The payment provider cannot be reached. Nothing has changed',
    );
    expect(leaveFor).not.toHaveBeenCalled();
  });

  it('offers no payment once the time to pay has passed', async () => {
    vi.mocked(getShopOrder).mockResolvedValue(
      answer(200, withDeposit({ payBy: '2027-03-01T21:59:00+13:00', checkoutUrl: null })),
    );
    render(<OrderPanel number="AKL01-000042" placed={false} />);

    await screen.findByRole('region', { name: 'Deposit' });
    expect(screen.queryByRole('button', { name: 'Pay the deposit' })).not.toBeInTheDocument();
  });

  it("back from the provider's page, reads the order again until the payment is confirmed", async () => {
    vi.mocked(getShopOrder)
      .mockResolvedValueOnce(answer(200, withDeposit()))
      .mockResolvedValue(
        answer(200, withDeposit({ status: 'Paid', paidAt: '2027-03-01T22:05:00+13:00' })),
      );
    render(<OrderPanel number="AKL01-000042" placed={false} paid />);

    expect(
      await screen.findByText('We are confirming your payment with the payment provider…'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Pay the deposit' })).not.toBeInTheDocument();
    await vi.advanceTimersByTimeAsync(confirmEvery);

    expect(await screen.findByRole('status')).toHaveTextContent(
      'Thank you: your deposit is paid, and the equipment is reserved for you.',
    );
    expect(screen.getByText('Status').nextElementSibling).toHaveTextContent('Paid');
    expect(screen.getByText('Paid', { selector: 'dt' }).nextElementSibling).toHaveTextContent(
      'Monday, 1 March 2027, 10:05 pm',
    );
    expect(getShopOrder).toHaveBeenCalledTimes(2);
  });
});

describe('InvoicePanel', () => {
  const invoice: InvoiceResponse = {
    number: 'AKL-INV-000007',
    orderNumber: 'AKL01-000042',
    issuedAt: '2027-03-04T17:30:00+13:00',
    customerCode: 'C-0001',
    customerName: 'Harbour Builders',
    branchCode: 'AKL01',
    branchName: 'Auckland',
    currency: 'NZD',
    taxRate: 0.15,
    lines: [
      {
        sku: 'EXC-17',
        name: 'Mini excavator',
        quantity: 1,
        isHalfDay: false,
        chargeableDays: 2,
        working: [],
        rentalCharge: nzd('315.00'),
        gross: nzd('360.00'),
        discount: nzd('45.00'),
        net: nzd('315.00'),
        units: ['EXC-0001'],
      },
    ],
    charges: [],
    gross: nzd('360.00'),
    discount: nzd('45.00'),
    subtotal: nzd('315.00'),
    hireTax: nzd('47.25'),
    chargesNet: nzd('0.00'),
    chargesTax: nzd('0.00'),
    total: nzd('362.25'),
    depositApplied: nzd('0.00'),
    paidAtBranch: nzd('362.25'),
    refundedAtBranch: nzd('0.00'),
    writtenOff: nzd('0.00'),
    writeOffReason: null,
  };

  it('shows the invoice with what was paid', async () => {
    vi.mocked(getShopOrderInvoice).mockResolvedValue(answer(200, invoice));
    render(<InvoicePanel number="AKL01-000042" />);

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Invoice AKL-INV-000007' }),
    ).toBeInTheDocument();
    expect(screen.getByText('Total').nextElementSibling).toHaveTextContent('$362.25');
    expect(screen.getByText('Paid at the branch').nextElementSibling).toHaveTextContent('$362.25');
    expect(screen.queryByText('Written off')).not.toBeInTheDocument();
  });

  it('says there is no invoice when the API has none', async () => {
    vi.mocked(getShopOrderInvoice).mockResolvedValue(answer(404));
    render(<InvoicePanel number="AKL01-000042" />);

    expect(await screen.findByRole('heading', { name: 'Invoice not found' })).toBeInTheDocument();
  });

  it('sends a signed-out visitor to sign in and back', async () => {
    vi.mocked(getShopOrderInvoice).mockResolvedValue(answer(401));
    render(<InvoicePanel number="AKL01-000042" />);

    await vi.waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith(
        '/account/sign-in?next=%2Faccount%2Forders%2FAKL01-000042%2Finvoice',
      ),
    );
  });
});

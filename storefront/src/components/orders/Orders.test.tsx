import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { cancelShopOrder, getShopOrder, listShopOrders } from '@/api/endpoints';
import type { ShopOrderResponse, ShopOrderSummary } from '@/api/model';
import { OrderList } from './OrderList';
import { OrderPanel } from './OrderPanel';

const router = { replace: vi.fn(), push: vi.fn(), refresh: vi.fn() };
vi.mock('next/navigation', () => ({ useRouter: () => router, usePathname: () => '/account' }));
vi.mock('@/api/endpoints', () => ({
  listShopOrders: vi.fn(),
  getShopOrder: vi.fn(),
  cancelShopOrder: vi.fn(),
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
  version: 'v1',
};

/** A response as the generated client gives it. */
const answer = (status: number, data: unknown = {}) =>
  ({ status, headers: new Headers(), data }) as never;

beforeEach(() => vi.clearAllMocks());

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

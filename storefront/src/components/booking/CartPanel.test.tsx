import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  getPublicBranch,
  getShopCart,
  holdShopCart,
  placeShopOrder,
  removeShopCartLine,
  setShopCart,
  updateShopCartLine,
} from '@/api/endpoints';
import type { CartResponse } from '@/api/model';
import { leaveFor } from '@/lib/deposits';
import { CartPanel } from './CartPanel';

const router = { replace: vi.fn(), push: vi.fn(), refresh: vi.fn() };
vi.mock('next/navigation', () => ({ useRouter: () => router, usePathname: () => '/cart' }));
vi.mock('@/api/endpoints', () => ({
  getShopCart: vi.fn(),
  setShopCart: vi.fn(),
  updateShopCartLine: vi.fn(),
  removeShopCartLine: vi.fn(),
  holdShopCart: vi.fn(),
  placeShopOrder: vi.fn(),
  getPublicBranch: vi.fn(),
}));
vi.mock('@/lib/deposits', async (original) => ({
  ...(await original<typeof import('@/lib/deposits')>()),
  leaveFor: vi.fn(),
}));

const nzd = (amount: string) => ({ amount, currency: 'NZD' as const });
const mini = {
  product: 'mini-excavator',
  name: 'Mini excavator',
  image: null,
  quantity: 1,
  held: true,
  heldUntil: '2027-03-01T22:15:00+13:00',
  price: {
    isHalfDay: false,
    chargeableDays: 3,
    gross: nzd('540.00'),
    discount: nzd('67.50'),
    net: nzd('472.50'),
  },
};
const cart: CartResponse = {
  branch: { slug: 'auckland', name: 'Auckland' },
  pickupAt: '2027-03-02T08:00:00+13:00',
  returnAt: '2027-03-04T17:00:00+13:00',
  lines: [mini],
  units: 1,
  price: {
    currency: 'NZD',
    discountPercent: 12.5,
    gross: nzd('540.00'),
    discount: nzd('67.50'),
    subtotal: nzd('472.50'),
    taxRate: 0.15,
    tax: nzd('70.88'),
    total: nzd('543.38'),
  },
  version: 'v1',
};
const branches = [
  {
    slug: 'auckland',
    name: 'Auckland',
    region: 'North',
    addressLine: '1 Made-up Road',
    city: 'Auckland',
    postcode: '1010',
    phone: '09 000 0000',
  },
];

/** A response as the generated client gives it. */
const answer = (status: number, data: unknown = {}) =>
  ({ status, headers: new Headers(), data }) as never;

async function renderCart(response: unknown = answer(200, cart)) {
  vi.mocked(getShopCart).mockResolvedValue(response as never);
  render(<CartPanel branches={branches} />);
}

beforeEach(() => {
  vi.clearAllMocks();
  // Twelve minutes before the hold runs out; only the clock is faked, not the timers.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-01T22:03:00+13:00'));
  vi.mocked(getPublicBranch).mockResolvedValue(answer(404));
});

afterEach(() => vi.useRealTimers());

describe('CartPanel', () => {
  it('sends a signed-out visitor to sign in and back', async () => {
    await renderCart(answer(401));

    await vi.waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith('/account/sign-in?next=%2Fcart'),
    );
  });

  it('says when the cart is empty', async () => {
    await renderCart(answer(200, { ...cart, lines: [], branch: null, version: null }));

    expect(await screen.findByText('Your cart is empty.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Find equipment to hire' })).toHaveAttribute(
      'href',
      '/equipment',
    );
  });

  it("shows the lines at the customer's prices, how long each is held, and the totals", async () => {
    await renderCart();

    const line = (await screen.findByRole('heading', { name: 'Mini excavator' })).closest('li')!;
    expect(line).toHaveTextContent('Held for you until 10:15 pm (12 min left).');
    expect(line).toHaveTextContent(
      '$472.50 for 1, charged for 3 days (list price $540.00, less $67.50).',
    );
    expect(screen.getByText('Your discount (12.5%)').nextElementSibling).toHaveTextContent(
      '−$67.50',
    );
    expect(screen.getByText('Total').nextElementSibling).toHaveTextContent('$543.38');
    expect(screen.getByText(/Pick up at/).textContent?.replace(/\s+/g, ' ')).toBe(
      'Pick up at Auckland on Tuesday, 2 March 2027, 8:00 am, and return by Thursday, 4 March 2027, 5:00 pm.',
    );
  });

  it('changes a quantity from the keyboard, and shows the reason one is refused', async () => {
    vi.mocked(updateShopCartLine).mockResolvedValue(
      answer(400, { errors: { quantity: ['A cart holds at most 20 units.'] } }),
    );
    await renderCart();
    const input = await screen.findByLabelText('How many Mini excavator');

    await userEvent.clear(input);
    await userEvent.type(input, '21{Enter}');

    expect(updateShopCartLine).toHaveBeenCalledWith('mini-excavator', { quantity: 21 });
    expect(await screen.findByText('A cart holds at most 20 units.')).toBeInTheDocument();
    expect(input).toHaveAttribute('aria-invalid', 'true');
  });

  it('removes a line and puts the focus back on the list', async () => {
    vi.mocked(removeShopCartLine).mockResolvedValue(
      answer(200, { ...cart, lines: [{ ...mini, product: 'loader', name: 'Loader' }] }),
    );
    await renderCart();

    await userEvent.click(await screen.findByRole('button', { name: 'Remove Mini excavator' }));

    expect(removeShopCartLine).toHaveBeenCalledWith('mini-excavator');
    expect(await screen.findByText('Mini excavator is out of your cart.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'In your cart' })).toHaveFocus();
  });

  it('holds expired lines again and says which could not be', async () => {
    const expired = { ...mini, held: false, heldUntil: null };
    vi.mocked(holdShopCart).mockResolvedValue(answer(200, { ...cart, lines: [expired] }));
    await renderCart(answer(200, { ...cart, lines: [expired] }));
    expect(
      await screen.findByText('No longer held: the units may go to someone else.'),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Hold again' }));

    expect(holdShopCart).toHaveBeenCalled();
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Not enough are free any more of: Mini excavator.',
    );
  });

  it("moves the whole cart to new dates with the cart's version", async () => {
    vi.mocked(setShopCart).mockResolvedValue(
      answer(200, { ...cart, returnAt: '2027-03-05T17:00:00+13:00', version: 'v2' }),
    );
    await renderCart();
    await userEvent.click(await screen.findByText('Change the branch or the dates'));

    fireEvent.change(screen.getByLabelText('Return date'), { target: { value: '2027-03-05' } });
    await userEvent.click(screen.getByRole('button', { name: 'Move my whole cart' }));

    expect(setShopCart).toHaveBeenCalledWith(
      { branch: 'auckland', pickupAt: '2027-03-02T08:00', returnAt: '2027-03-05T17:00' },
      { headers: { 'If-Match': '"v1"' } },
    );
    expect(await screen.findByText('Your whole cart moved to the new dates.')).toBeInTheDocument();
    expect(screen.getByText(/return by Friday, 5 March 2027/)).toBeInTheDocument();
  });

  it("places the order with the cart's version, the total shown and a key, then shows the order", async () => {
    vi.mocked(placeShopOrder).mockResolvedValue(answer(201, { number: 'AKL01-000042' }));
    await renderCart();

    await userEvent.click(await screen.findByRole('button', { name: 'Place my order' }));

    const [body, options] = vi.mocked(placeShopOrder).mock.calls[0]!;
    expect(body).toEqual({ expectedTotal: '543.38' });
    expect(options?.headers).toMatchObject({ 'If-Match': '"v1"' });
    expect((options?.headers as Record<string, string>)['Idempotency-Key']).toMatch(
      /^[0-9a-f-]{32,36}$/,
    );
    await vi.waitFor(() =>
      expect(router.push).toHaveBeenCalledWith('/account/orders/AKL01-000042?placed=1'),
    );
  });

  it("goes to the deposit's checkout page once the order is placed", async () => {
    vi.mocked(placeShopOrder).mockResolvedValue(
      answer(201, {
        number: 'AKL01-000042',
        deposit: { status: 'Pending', checkoutUrl: 'https://checkout.example/cs_test_1' },
      }),
    );
    await renderCart();

    await userEvent.click(await screen.findByRole('button', { name: 'Place my order' }));

    await vi.waitFor(() =>
      expect(leaveFor).toHaveBeenCalledWith('https://checkout.example/cs_test_1'),
    );
    expect(router.push).not.toHaveBeenCalled();
  });

  it("shows the order when its deposit's page could not be made, or is no web page", async () => {
    vi.mocked(placeShopOrder).mockResolvedValue(
      answer(201, {
        number: 'AKL01-000042',
        deposit: { status: 'Pending', checkoutUrl: 'javascript:alert(1)' },
      }),
    );
    await renderCart();

    await userEvent.click(await screen.findByRole('button', { name: 'Place my order' }));

    await vi.waitFor(() =>
      expect(router.push).toHaveBeenCalledWith('/account/orders/AKL01-000042?placed=1'),
    );
    expect(leaveFor).not.toHaveBeenCalled();
  });

  it('shows a changed total and places the order at it once accepted', async () => {
    vi.mocked(placeShopOrder)
      .mockResolvedValueOnce(answer(409, { code: 'PRICE_CHANGED', total: nzd('560.00') }))
      .mockResolvedValueOnce(answer(201, { number: 'AKL01-000043' }));
    await renderCart();

    await userEvent.click(await screen.findByRole('button', { name: 'Place my order' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The total is now $560.00, not $543.38.',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Place my order at $560.00' }));
    expect(vi.mocked(placeShopOrder).mock.calls[1]![0]).toEqual({ expectedTotal: '560.00' });
  });

  it('sends an order that got no answer again with the same key', async () => {
    vi.mocked(placeShopOrder)
      .mockResolvedValueOnce(answer(0, undefined))
      .mockResolvedValueOnce(answer(201, { number: 'AKL01-000044' }));
    await renderCart();

    await userEvent.click(await screen.findByRole('button', { name: 'Place my order' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'We could not tell whether your order went through.',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Place my order' }));

    const keys = vi
      .mocked(placeShopOrder)
      .mock.calls.map(
        ([, options]) => (options?.headers as Record<string, string>)['Idempotency-Key'],
      );
    expect(keys[0]).toBe(keys[1]);
  });

  it('names the product that is no longer free', async () => {
    vi.mocked(placeShopOrder).mockResolvedValue(
      answer(409, { code: 'NOT_AVAILABLE', product: 'mini-excavator' }),
    );
    await renderCart();

    await userEvent.click(await screen.findByRole('button', { name: 'Place my order' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Mini excavator is no longer free for these dates.',
    );
    expect(getShopCart).toHaveBeenCalledTimes(2);
  });

  it('says why an account cannot book', async () => {
    await renderCart(
      answer(403, { detail: 'Your account cannot book online. Please call the branch.' }),
    );

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Your account cannot book online. Please call the branch.',
    );
    expect(within(document.body).queryByRole('button')).not.toBeInTheDocument();
  });
});

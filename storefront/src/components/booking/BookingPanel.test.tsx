import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  addShopCartLine,
  getPublicAvailability,
  getPublicBranch,
  getShopCart,
  setShopCart,
} from '@/api/endpoints';
import type {
  CartResponse,
  PublicAvailability,
  PublicBranch,
  PublicBranchSummary,
} from '@/api/model';
import { BookingPanel } from './BookingPanel';

vi.mock('@/api/endpoints', () => ({
  getShopCart: vi.fn(),
  setShopCart: vi.fn(),
  addShopCartLine: vi.fn(),
  getPublicBranch: vi.fn(),
  getPublicAvailability: vi.fn(),
  listPublicAlternatives: vi.fn(async () => ({ status: 200, headers: new Headers(), data: [] })),
}));

const path = '/equipment/excavators/mini-excavator';
const summary = (slug: string, name: string): PublicBranchSummary => ({
  slug,
  name,
  region: 'North',
  addressLine: '1 Made-up Road',
  city: name,
  postcode: '1010',
  phone: '09 000 0000',
});
const branches = [summary('auckland', 'Auckland'), summary('wellington', 'Wellington')];
const weekday = (dayOfWeek: PublicBranch['openingHours'][number]['dayOfWeek']) => ({
  dayOfWeek,
  opensAt: '07:00:00',
  closesAt: '17:00:00',
});
const auckland: PublicBranch = {
  ...summary('auckland', 'Auckland'),
  openingHours: [
    weekday('Monday'),
    weekday('Tuesday'),
    weekday('Wednesday'),
    weekday('Thursday'),
    weekday('Friday'),
  ],
  closures: [{ date: '2027-03-08', reason: 'Staff training' }],
};
const emptyCart: CartResponse = {
  branch: null,
  pickupAt: null,
  returnAt: null,
  lines: [],
  units: 0,
  price: null,
  version: null,
};
const nzd = (amount: string) => ({ amount, currency: 'NZD' as const });
const loaderCart: CartResponse = {
  branch: { slug: 'auckland', name: 'Auckland' },
  pickupAt: '2027-03-02T08:00:00+13:00',
  returnAt: '2027-03-04T17:00:00+13:00',
  lines: [
    {
      product: 'loader',
      name: 'Loader',
      image: null,
      quantity: 1,
      held: true,
      heldUntil: '2027-03-01T22:15:00+13:00',
      price: null,
    },
  ],
  units: 1,
  price: null,
  version: 'v1',
};
const available: PublicAvailability = {
  branch: 'auckland',
  product: 'mini-excavator',
  quantity: 1,
  from: '2027-03-02T07:00',
  to: '2027-03-04T17:00',
  band: 'Available',
  price: {
    currency: 'NZD',
    isHalfDay: false,
    chargeableDays: 3,
    subtotal: nzd('540.00'),
    taxRate: 0.15,
    tax: nzd('81.00'),
    total: nzd('621.00'),
  },
};

/** A response as the generated client gives it. */
const answer = (status: number, data: unknown = {}) =>
  ({ status, headers: new Headers(), data }) as never;

function renderPanel(cart: unknown = answer(200, emptyCart)) {
  vi.mocked(getShopCart).mockResolvedValue(cart as never);
  return render(
    <BookingPanel
      product={{ slug: 'mini-excavator', name: 'Mini excavator' }}
      branches={branches}
      path={path}
    />,
  );
}

/** Auckland, Tuesday 2 to Thursday 4 March, the times filled in from the branch's hours. */
async function chooseTuesdayToThursday() {
  await userEvent.selectOptions(screen.getByLabelText('Branch'), 'auckland');
  await screen.findByText('Opening hours at Auckland');
  fireEvent.change(screen.getByLabelText('Pickup date'), { target: { value: '2027-03-02' } });
  fireEvent.change(screen.getByLabelText('Return date'), { target: { value: '2027-03-04' } });
}

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(getPublicBranch).mockResolvedValue(answer(200, auckland));
  vi.mocked(getPublicAvailability).mockResolvedValue(answer(200, available));
});

afterEach(() => window.history.replaceState(null, '', '/'));

describe('BookingPanel', () => {
  it('shows the band and the list price for the branch, the dates and how many', async () => {
    renderPanel();

    await chooseTuesdayToThursday();

    expect(screen.getByLabelText('Pickup time')).toHaveValue('07:00');
    expect(screen.getByLabelText('Return time')).toHaveValue('17:00');
    expect(screen.getByText('Open 7:00 am to 5:00 pm on Tuesday.')).toBeInTheDocument();
    expect(await screen.findByText('Available for these dates.')).toBeInTheDocument();
    expect(screen.getByText('$621.00')).toBeInTheDocument();
    expect(screen.getByText('Tax (15%)')).toBeInTheDocument();
    expect(screen.getByText(/charged for 3 days/)).toBeInTheDocument();
    expect(getPublicAvailability).toHaveBeenLastCalledWith({
      branch: 'auckland',
      product: 'mini-excavator',
      quantity: 1,
      from: '2027-03-02T07:00',
      to: '2027-03-04T17:00',
    });
  });

  it("says when the branch is closed on a day, and shows the API's field errors on the fields", async () => {
    vi.mocked(getPublicAvailability).mockResolvedValue(
      answer(400, { errors: { from: ['Auckland is closed on Monday 8 March 2027.'] } }),
    );
    renderPanel();
    await userEvent.selectOptions(screen.getByLabelText('Branch'), 'auckland');
    await screen.findByText('Opening hours at Auckland');

    fireEvent.change(screen.getByLabelText('Pickup date'), { target: { value: '2027-03-08' } });
    fireEvent.change(screen.getByLabelText('Pickup time'), { target: { value: '08:00' } });
    fireEvent.change(screen.getByLabelText('Return date'), { target: { value: '2027-03-09' } });

    expect(
      screen.getByText('Auckland is closed on Monday, 8 March 2027: Staff training.'),
    ).toBeInTheDocument();
    expect(
      await screen.findByText('Auckland is closed on Monday 8 March 2027.'),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Pickup date')).toHaveAttribute('aria-invalid', 'true');
  });

  it('offers a signed-out visitor to sign in, coming back to the same choice', async () => {
    renderPanel(answer(401));

    await chooseTuesdayToThursday();
    await userEvent.clear(screen.getByLabelText('How many'));
    await userEvent.type(screen.getByLabelText('How many'), '2');

    const link = await screen.findByRole('link', { name: 'Sign in to book' });
    const next = new URL(link.getAttribute('href') ?? '', 'http://localhost').searchParams.get(
      'next',
    );
    expect(next).toBe(
      `${path}?branch=auckland&from=2027-03-02T07%3A00&to=2027-03-04T17%3A00&quantity=2`,
    );
    expect(screen.queryByRole('button', { name: 'Add to cart' })).not.toBeInTheDocument();
  });

  it('comes back from signing in with the choice in the address', async () => {
    window.history.replaceState(
      null,
      '',
      `${path}?branch=auckland&from=2027-03-02T08:00&to=2027-03-04T17:00&quantity=2`,
    );
    renderPanel(answer(200, loaderCart));

    await vi.waitFor(() => expect(screen.getByLabelText('Branch')).toHaveValue('auckland'));
    expect(screen.getByLabelText('Pickup date')).toHaveValue('2027-03-02');
    expect(screen.getByLabelText('Pickup time')).toHaveValue('08:00');
    expect(screen.getByLabelText('How many')).toHaveValue(2);
  });

  it('adds to the cart with the branch and the period, and says until when it is held', async () => {
    vi.mocked(addShopCartLine).mockResolvedValue(
      answer(200, {
        ...loaderCart,
        lines: [{ ...loaderCart.lines[0], product: 'mini-excavator', name: 'Mini excavator' }],
      }),
    );
    renderPanel();
    await chooseTuesdayToThursday();

    await userEvent.click(await screen.findByRole('button', { name: 'Add to cart' }));

    expect(addShopCartLine).toHaveBeenCalledWith({
      product: 'mini-excavator',
      quantity: 1,
      branch: 'auckland',
      pickupAt: '2027-03-02T07:00',
      returnAt: '2027-03-04T17:00',
    });
    const status = await screen.findByRole('status');
    expect(status).toHaveTextContent('Added to your cart. We hold it for you until 10:15 pm.');
    expect(within(status).getByRole('link', { name: 'Go to your cart' })).toHaveAttribute(
      'href',
      '/cart',
    );
  });

  it('says why when the units are gone, and leaves the choice as it was', async () => {
    vi.mocked(addShopCartLine).mockResolvedValue(
      answer(409, {
        code: 'NOT_AVAILABLE',
        detail: 'Not enough of the Mini excavator are free at this branch for these dates.',
      }),
    );
    renderPanel();
    await chooseTuesdayToThursday();

    await userEvent.click(await screen.findByRole('button', { name: 'Add to cart' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Not enough of the Mini excavator are free at this branch for these dates.',
    );
    expect(screen.getByLabelText('Pickup date')).toHaveValue('2027-03-02');
  });

  it("uses the cart's branch and period, and asks before changing the whole cart", async () => {
    vi.mocked(setShopCart).mockResolvedValue(
      answer(200, { ...loaderCart, returnAt: '2027-03-05T17:00:00+13:00', version: 'v2' }),
    );
    vi.mocked(addShopCartLine).mockResolvedValue(answer(200, loaderCart));
    renderPanel(answer(200, loaderCart));

    await vi.waitFor(() => expect(screen.getByLabelText('Branch')).toHaveValue('auckland'));
    expect(screen.getByLabelText('Return date')).toHaveValue('2027-03-04');
    fireEvent.change(screen.getByLabelText('Return date'), { target: { value: '2027-03-05' } });
    await userEvent.click(screen.getByRole('button', { name: 'Add to cart' }));

    const question = screen.getByRole('group', { name: 'Change your whole cart?' });
    expect(question).toHaveFocus();
    expect(question).toHaveTextContent(
      'Your cart is for Auckland, Tuesday, 2 March 2027, 8:00 am to Thursday, 4 March 2027, 5:00 pm.',
    );
    expect(setShopCart).not.toHaveBeenCalled();
    expect(addShopCartLine).not.toHaveBeenCalled();

    await userEvent.click(within(question).getByRole('button', { name: 'Change my cart and add' }));

    expect(setShopCart).toHaveBeenCalledWith(
      { branch: 'auckland', pickupAt: '2027-03-02T08:00', returnAt: '2027-03-05T17:00' },
      { headers: { 'If-Match': '"v1"' } },
    );
    await vi.waitFor(() =>
      expect(addShopCartLine).toHaveBeenCalledWith(
        expect.objectContaining({ returnAt: '2027-03-05T17:00' }),
      ),
    );
  });

  it('keeps the cart as it is when the customer says so', async () => {
    renderPanel(answer(200, loaderCart));
    await vi.waitFor(() => expect(screen.getByLabelText('Branch')).toHaveValue('auckland'));
    await userEvent.selectOptions(screen.getByLabelText('Branch'), 'wellington');
    await userEvent.click(screen.getByRole('button', { name: 'Add to cart' }));

    await userEvent.click(screen.getByRole('button', { name: 'Keep my cart as it is' }));

    expect(screen.getByLabelText('Branch')).toHaveValue('auckland');
    expect(
      screen.queryByRole('group', { name: 'Change your whole cart?' }),
    ).not.toBeInTheDocument();
    expect(setShopCart).not.toHaveBeenCalled();
  });

  it('says which product keeps the cart where it is', async () => {
    vi.mocked(setShopCart).mockResolvedValue(
      answer(409, { code: 'NOT_AVAILABLE', product: 'loader' }),
    );
    renderPanel(answer(200, loaderCart));
    await vi.waitFor(() => expect(screen.getByLabelText('Branch')).toHaveValue('auckland'));
    fireEvent.change(screen.getByLabelText('Return date'), { target: { value: '2027-03-05' } });
    await userEvent.click(screen.getByRole('button', { name: 'Add to cart' }));

    await userEvent.click(screen.getByRole('button', { name: 'Change my cart and add' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Loader cannot be held for the new branch and dates, so your cart has not changed.',
    );
    expect(addShopCartLine).not.toHaveBeenCalled();
  });

  it('says why an account cannot book online', async () => {
    renderPanel(
      answer(403, { code: 'FORBIDDEN', detail: 'Confirm your email address before you book.' }),
    );

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Confirm your email address before you book.',
    );
    expect(screen.queryByRole('button', { name: 'Add to cart' })).not.toBeInTheDocument();
  });
});

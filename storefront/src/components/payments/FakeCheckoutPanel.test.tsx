import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { getFakeCheckout, payFakeCheckout } from '@/api/endpoints';
import type { FakeCheckoutResponse } from '@/api/model';
import { leaveFor } from '@/lib/deposits';
import { FakeCheckoutPanel } from './FakeCheckoutPanel';

const router = { replace: vi.fn(), push: vi.fn(), refresh: vi.fn() };
vi.mock('next/navigation', () => ({
  useRouter: () => router,
  usePathname: () => '/fake-checkout',
}));
vi.mock('@/api/endpoints', () => ({ getFakeCheckout: vi.fn(), payFakeCheckout: vi.fn() }));
vi.mock('@/lib/deposits', async (original) => ({
  ...(await original<typeof import('@/lib/deposits')>()),
  leaveFor: vi.fn(),
}));

const session: FakeCheckoutResponse = {
  session: 'cs_fake_0123456789abcdef01234567',
  description: 'Deposit for Mimic Hire booking AKL01-000042',
  amount: { amount: '72.45', currency: 'NZD' },
  state: 'Open',
  expiresAt: '2027-03-01T09:31:00+00:00',
  successUrl: 'http://localhost:5190/account/orders/AKL01-000042?paid=1',
  cancelUrl: 'http://localhost:5190/account/orders/AKL01-000042',
};

const answer = (status: number, data: unknown = {}) =>
  ({ status, headers: new Headers(), data }) as never;

beforeEach(() => vi.clearAllMocks());

describe('FakeCheckoutPanel', () => {
  it('says it is a test page, and pays and goes back to the order', async () => {
    vi.mocked(getFakeCheckout).mockResolvedValue(answer(200, session));
    vi.mocked(payFakeCheckout).mockResolvedValue(answer(200, { ...session, state: 'Complete' }));
    render(<FakeCheckoutPanel session={session.session} />);

    expect(await screen.findByText(/Test payment page/)).toHaveTextContent('no money moves');
    expect(screen.getByText('Amount').nextElementSibling).toHaveTextContent('$72.45');
    expect(screen.getByRole('link', { name: 'Cancel and go back' })).toHaveAttribute(
      'href',
      session.cancelUrl,
    );

    await userEvent.click(screen.getByRole('button', { name: 'Pay $72.45' }));

    expect(payFakeCheckout).toHaveBeenCalledWith(session.session);
    expect(leaveFor).toHaveBeenCalledWith(session.successUrl);
  });

  it('says why a closed session cannot be paid', async () => {
    vi.mocked(getFakeCheckout).mockResolvedValue(answer(200, session));
    vi.mocked(payFakeCheckout).mockResolvedValue(
      answer(409, { code: 'INVALID_TRANSITION', detail: 'Its time has passed.' }),
    );
    render(<FakeCheckoutPanel session={session.session} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Pay $72.45' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Its time has passed.');
    expect(leaveFor).not.toHaveBeenCalled();
  });

  it('is not found for an unknown session or a name that is no session, and sends a signed-out visitor to sign in', async () => {
    vi.mocked(getFakeCheckout)
      .mockResolvedValueOnce(answer(404))
      .mockResolvedValueOnce(answer(401));
    const { unmount } = render(<FakeCheckoutPanel session="cs_fake_unknown" />);
    expect(await screen.findByText(/We cannot find that payment/)).toBeInTheDocument();
    unmount();

    render(<FakeCheckoutPanel session="../../api/shop/me" />);
    expect(screen.getByText(/We cannot find that payment/)).toBeInTheDocument();
    expect(getFakeCheckout).toHaveBeenCalledTimes(1);

    render(<FakeCheckoutPanel session={session.session} />);
    await vi.waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith(
        `/account/sign-in?next=${encodeURIComponent(`/fake-checkout/${session.session}`)}`,
      ),
    );
  });
});

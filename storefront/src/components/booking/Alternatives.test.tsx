import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { listPublicAlternatives } from '@/api/endpoints';
import type { PublicAlternative } from '@/api/model';
import { Alternatives, describeAlternative } from './Alternatives';

vi.mock('@/api/endpoints', () => ({ listPublicAlternatives: vi.fn() }));

const choice = {
  branch: 'auckland',
  from: '2027-03-02T08:00',
  to: '2027-03-04T17:00',
  quantity: 1,
};
const nzd = (amount: string) => ({ amount, currency: 'NZD' as const });
const price = {
  currency: 'NZD' as const,
  isHalfDay: false,
  chargeableDays: 3,
  subtotal: nzd('540.00'),
  taxRate: 0.15,
  tax: nzd('81.00'),
  total: nzd('621.00'),
};
const hamilton: PublicAlternative = {
  branch: 'hamilton',
  branchName: 'Hamilton',
  from: '2027-03-02T08:00:00+13:00',
  to: '2027-03-04T17:00:00+13:00',
  shiftDays: 0,
  band: 'Few',
  price,
};
const later: PublicAlternative = {
  branch: 'auckland',
  branchName: 'Auckland',
  from: '2027-03-08T08:00:00+13:00',
  to: '2027-03-10T17:00:00+13:00',
  shiftDays: 6,
  band: 'Available',
  price: null,
};

beforeEach(() => {
  vi.mocked(listPublicAlternatives).mockReset();
});

describe('describeAlternative', () => {
  it('says other branch on the same dates, or how many days earlier or later', () => {
    expect(describeAlternative(hamilton)).toBe('Hamilton, on your dates');
    expect(describeAlternative(later)).toBe('Auckland, 6 days later');
    expect(describeAlternative({ ...later, shiftDays: -1 })).toBe('Auckland, 1 day earlier');
  });
});

describe('Alternatives', () => {
  it('lists the options with what is left and the price, and hands the chosen one back', async () => {
    vi.mocked(listPublicAlternatives).mockResolvedValue({
      status: 200,
      headers: new Headers(),
      data: [hamilton, later],
    });
    const onUse = vi.fn();
    const user = userEvent.setup();

    render(<Alternatives choice={choice} product="mini" onUse={onUse} />);

    expect(await screen.findByText('Hamilton, on your dates')).toBeInTheDocument();
    expect(screen.getByText(/Only a few left, \$621\.00 with tax for 3 days/)).toBeInTheDocument();
    expect(listPublicAlternatives).toHaveBeenCalledExactlyOnceWith({ ...choice, product: 'mini' });
    await user.click(screen.getAllByRole('button', { name: 'Use these dates' })[1]!);
    expect(onUse).toHaveBeenCalledExactlyOnceWith(later);
  });

  it('says so when nothing else is free', async () => {
    vi.mocked(listPublicAlternatives).mockResolvedValue({
      status: 200,
      headers: new Headers(),
      data: [],
    });

    render(<Alternatives choice={choice} product="mini" onUse={vi.fn()} />);

    expect(await screen.findByText(/Nothing else is free nearby/)).toBeInTheDocument();
  });

  it('shows nothing when the read fails', async () => {
    vi.mocked(listPublicAlternatives).mockRejectedValue(new Error('down'));

    const { container } = render(<Alternatives choice={choice} product="mini" onUse={vi.fn()} />);

    await vi.waitFor(() => expect(screen.queryByText(/Looking for/)).not.toBeInTheDocument());
    expect(container).toBeEmptyDOMElement();
  });
});

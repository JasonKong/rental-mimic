import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { getPublicBranch, listPublicProductAvailability } from '@/api/endpoints';
import type { PublicBranch, PublicBranchSummary } from '@/api/model';
import {
  ChoiceItem,
  ChoiceLink,
  ChoiceNote,
  ChoiceSummary,
  ListChoiceForm,
  ListChoiceProvider,
} from './ListChoice';

const navigation = vi.hoisted(() => ({ search: '', push: vi.fn() }));
vi.mock('next/navigation', () => ({
  usePathname: () => '/equipment/excavators',
  useRouter: () => ({ push: navigation.push }),
  useSearchParams: () => new URLSearchParams(navigation.search),
}));
vi.mock('@/api/endpoints', () => ({
  getPublicBranch: vi.fn(),
  listPublicProductAvailability: vi.fn(),
}));

const chosen = '?branch=auckland&from=2027-03-02T08:00&to=2027-03-04T17:00';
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

function list() {
  return (
    <ListChoiceProvider slugs={['mini', 'big']}>
      <ChoiceSummary />
      <ul>
        {['mini', 'big'].map((slug) => (
          <ChoiceItem key={slug} slug={slug}>
            <ChoiceLink href={`/equipment/excavators/${slug}`}>{slug}</ChoiceLink>
            <ChoiceNote slug={slug} />
          </ChoiceItem>
        ))}
      </ul>
    </ListChoiceProvider>
  );
}

function answer(...items: { product: string; band: 'Available' | 'Few' | 'None' }[]) {
  vi.mocked(listPublicProductAvailability).mockResolvedValue({
    status: 200,
    headers: new Headers(),
    data: items.map((item) => ({ ...item, price: item.band === 'None' ? null : price })),
  });
}

beforeEach(() => {
  navigation.search = '';
  navigation.push.mockReset();
  vi.mocked(listPublicProductAvailability).mockReset();
  vi.mocked(getPublicBranch).mockReset();
});

describe('a list with a choice in its address', () => {
  it('reads the page’s products once and shows what is free and the price', async () => {
    navigation.search = chosen;
    answer({ product: 'mini', band: 'Available' }, { product: 'big', band: 'None' });

    render(list());

    expect(await screen.findByText('Available for these dates.')).toBeInTheDocument();
    expect(screen.getByText('Not available for these dates.')).toBeInTheDocument();
    expect(screen.getByText('$621.00 for one, for 3 days with tax')).toBeInTheDocument();
    expect(listPublicProductAvailability).toHaveBeenCalledExactlyOnceWith({
      branch: 'auckland',
      from: '2027-03-02T08:00',
      to: '2027-03-04T17:00',
      product: ['mini', 'big'],
    });
  });

  it('links each product with the choice, so the booking panel starts with it', async () => {
    navigation.search = chosen;
    answer({ product: 'mini', band: 'Available' }, { product: 'big', band: 'Few' });

    render(list());

    await screen.findAllByText(/for these dates/);
    expect(screen.getByRole('link', { name: 'mini' })).toHaveAttribute(
      'href',
      '/equipment/excavators/mini?branch=auckland&from=2027-03-02T08%3A00&to=2027-03-04T17%3A00',
    );
  });

  it('hides the products that are not free when asked, and says how many', async () => {
    navigation.search = `${chosen}&hideNone=1`;
    answer({ product: 'mini', band: 'Available' }, { product: 'big', band: 'None' });

    render(list());

    expect(await screen.findByText(/1 product on this page is hidden/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'big' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'mini' })).toBeInTheDocument();
  });

  it('says why when the dates cannot be booked, and leaves the list alone', async () => {
    navigation.search = chosen;
    vi.mocked(listPublicProductAvailability).mockResolvedValue({
      status: 400,
      headers: new Headers(),
      data: {
        code: 'VALIDATION_FAILED',
        errors: { from: ['Choose a pickup that is not in the past.'] },
      } as never,
    });

    render(list());

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Choose a pickup that is not in the past.',
    );
    expect(screen.getByRole('link', { name: 'big' })).toBeInTheDocument();
  });

  it('asks for nothing without a choice', () => {
    render(list());

    expect(listPublicProductAvailability).not.toHaveBeenCalled();
    expect(screen.getByRole('link', { name: 'mini' })).toHaveAttribute(
      'href',
      '/equipment/excavators/mini',
    );
  });
});

describe('ListChoiceForm', () => {
  const summary = (slug: string, name: string): PublicBranchSummary => ({
    slug,
    name,
    region: 'North',
    addressLine: '1 Made-up Road',
    city: name,
    postcode: '1010',
    phone: '09 000 0000',
  });
  const weekday = (dayOfWeek: PublicBranch['openingHours'][number]['dayOfWeek']) => ({
    dayOfWeek,
    opensAt: '07:00:00',
    closesAt: '17:00:00',
  });
  const auckland: PublicBranch = {
    ...summary('auckland', 'Auckland'),
    openingHours: [weekday('Tuesday'), weekday('Wednesday'), weekday('Thursday')],
    closures: [],
  };

  async function fill(pickup: string, back: string) {
    const user = userEvent.setup();
    vi.mocked(getPublicBranch).mockResolvedValue({
      status: 200,
      headers: new Headers(),
      data: auckland,
    });
    render(<ListChoiceForm branches={[summary('auckland', 'Auckland')]} />);
    await user.selectOptions(screen.getByLabelText('Branch'), 'auckland');
    await vi.waitFor(() => expect(getPublicBranch).toHaveBeenCalled());
    await user.type(screen.getByLabelText('Pickup date'), pickup);
    await user.type(screen.getByLabelText('Return date'), back);
    await user.click(screen.getByLabelText('Hide what is not available'));
    return user;
  }

  it('takes the branch’s opening time for the pickup and its closing time for the return', async () => {
    const user = await fill('2027-03-02', '2027-03-04');
    // The details arrive after the branch is chosen.
    await vi.waitFor(() => expect(getPublicBranch).toHaveBeenCalled());
    await new Promise((resolve) => setTimeout(resolve, 0));

    await user.click(screen.getByRole('button', { name: 'Show what is free' }));

    expect(navigation.push).toHaveBeenCalledExactlyOnceWith(
      '/equipment/excavators?branch=auckland&from=2027-03-02T07%3A00&to=2027-03-04T17%3A00&hideNone=1',
    );
  });

  it('says when the branch is closed on a chosen day, and goes nowhere', async () => {
    const user = await fill('2027-03-07', '2027-03-09');
    await new Promise((resolve) => setTimeout(resolve, 0));

    await user.click(screen.getByRole('button', { name: 'Show what is free' }));

    expect(within(screen.getByRole('alert')).getByText(/closed on/)).toBeInTheDocument();
    expect(navigation.push).not.toHaveBeenCalled();
  });

  it('asks for the missing parts', async () => {
    const user = userEvent.setup();
    render(<ListChoiceForm branches={[summary('auckland', 'Auckland')]} />);

    await user.click(screen.getByRole('button', { name: 'Show what is free' }));

    expect(screen.getByRole('alert')).toHaveTextContent('Choose a branch');
  });
});

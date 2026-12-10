import { render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { PublicBranch } from '@/api/model';
import { getBranch, getBranches } from '@/lib/branches';
import BranchPage, { generateMetadata } from './[branch]/page';
import BranchesPage from './page';

vi.mock('@/lib/branches', () => ({ getBranches: vi.fn(), getBranch: vi.fn() }));
vi.mock('@/lib/catalogue', () => ({
  getCategories: vi.fn(async () => [
    { slug: 'earthmoving', name: 'Earthmoving', productCount: 3, children: [] },
  ]),
}));

const auckland: PublicBranch = {
  slug: 'auckland-central',
  name: 'Auckland Central',
  region: 'North Island',
  addressLine: '1 Made-up Road',
  city: 'Auckland',
  postcode: '1010',
  phone: '09 000 0000',
  openingHours: [
    { dayOfWeek: 'Monday', opensAt: '07:00:00', closesAt: '17:00:00' },
    { dayOfWeek: 'Saturday', opensAt: '08:00:00', closesAt: '12:30:00' },
  ],
  closures: [
    { date: '2027-04-02', reason: 'Good Friday' },
    { date: '2027-04-05', reason: 'Easter Monday' },
  ],
};

function summaryOf({ slug, name, region, addressLine, city, postcode, phone }: PublicBranch) {
  return { slug, name, region, addressLine, city, postcode, phone };
}

const params = (branch: string) => ({ params: Promise.resolve({ branch }) });

afterEach(() => vi.clearAllMocks());

describe('branches page', () => {
  it('lists the branches under their regions, linking each to its page', async () => {
    vi.mocked(getBranches).mockResolvedValue([
      summaryOf(auckland),
      { ...summaryOf(auckland), slug: 'hamilton', name: 'Hamilton', city: 'Hamilton' },
      { ...summaryOf(auckland), slug: 'sydney', name: 'Sydney', region: 'Australia' },
    ]);

    render(await BranchesPage());

    expect(screen.getByRole('heading', { level: 1, name: 'Branches' })).toBeInTheDocument();
    const north = screen.getByRole('region', { name: 'North Island' });
    expect(
      within(north)
        .getAllByRole('heading', { level: 3 })
        .map((heading) => heading.textContent),
    ).toEqual(['Auckland Central', 'Hamilton']);
    expect(within(north).getByRole('link', { name: 'Auckland Central' })).toHaveAttribute(
      'href',
      '/branches/auckland-central',
    );
    expect(within(north).getAllByRole('link', { name: '09 000 0000' })[0]).toHaveAttribute(
      'href',
      'tel:090000000',
    );
    expect(screen.getByRole('region', { name: 'Australia' })).toBeInTheDocument();
  });

  it('says so when no branch is open', async () => {
    vi.mocked(getBranches).mockResolvedValue([]);

    render(await BranchesPage());

    expect(screen.getByText('No branches are open at the moment.')).toBeInTheDocument();
  });
});

describe('branch page', () => {
  it('shows the address, the hours from Monday with closed days, and the closures', async () => {
    vi.mocked(getBranch).mockResolvedValue(auckland);

    render(await BranchPage(params('auckland-central')));

    expect(getBranch).toHaveBeenCalledWith('auckland-central');
    expect(screen.getByRole('heading', { level: 1, name: 'Auckland Central' })).toBeInTheDocument();
    expect(screen.getByText(/1 Made-up Road/)).toBeInTheDocument();
    expect(screen.getAllByRole('row').map((row) => row.textContent)).toEqual([
      'Monday7:00 am to 5:00 pm',
      'TuesdayClosed',
      'WednesdayClosed',
      'ThursdayClosed',
      'FridayClosed',
      'Saturday8:00 am to 12:30 pm',
      'SundayClosed',
    ]);
    const closures = screen.getByRole('region', { name: 'Closed in the next eight weeks' });
    expect(
      within(closures)
        .getAllByRole('listitem')
        .map((item) => item.textContent),
    ).toEqual(['Friday, 2 April 2027: Good Friday', 'Monday, 5 April 2027: Easter Monday']);
    expect(within(closures).getByText('Friday, 2 April 2027')).toHaveAttribute(
      'datetime',
      '2027-04-02',
    );
  });

  it('links the categories and how hiring works', async () => {
    vi.mocked(getBranch).mockResolvedValue(auckland);

    render(await BranchPage({ params: Promise.resolve({ branch: 'auckland-central' }) }));

    expect(screen.getByRole('heading', { name: 'Hire from Auckland Central' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Earthmoving' })).toHaveAttribute(
      'href',
      '/equipment/earthmoving',
    );
    expect(screen.getByRole('link', { name: 'Read how hiring works' })).toHaveAttribute(
      'href',
      '/how-hiring-works',
    );
  });

  it('says when there are no closures coming', async () => {
    vi.mocked(getBranch).mockResolvedValue({ ...auckland, closures: [] });

    render(await BranchPage(params('auckland-central')));

    expect(screen.getByText('No closures in the next eight weeks.')).toBeInTheDocument();
  });

  it('is not found for a branch the API does not have', async () => {
    vi.mocked(getBranch).mockResolvedValue(null);

    await expect(BranchPage(params('gone'))).rejects.toMatchObject({
      digest: expect.stringContaining('404'),
    });
    expect(await generateMetadata(params('gone'))).toEqual({ title: 'Branch not found' });
  });

  it('names the branch and its city in the page title and description, at its own address', async () => {
    vi.mocked(getBranch).mockResolvedValue(auckland);

    expect(await generateMetadata(params('auckland-central'))).toMatchObject({
      title: 'Auckland Central branch',
      description:
        'Opening hours, closures, address and phone number of Mimic Hire Auckland Central, Auckland.',
      alternates: { canonical: '/branches/auckland-central' },
      openGraph: {
        url: '/branches/auckland-central',
        title: 'Auckland Central branch · Mimic Hire',
      },
    });
  });
});

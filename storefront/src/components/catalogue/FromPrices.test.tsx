import { render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { getPublicRates, getShopRates } from '@/api/endpoints';
import { FromPrice, FromPricesProvider } from './FromPrices';

vi.mock('@/api/endpoints', () => ({
  getPublicRates: vi.fn(),
  getShopRates: vi.fn(async () => ({ status: 401, headers: new Headers(), data: {} })),
}));

const branch = { slug: 'auckland', name: 'Auckland' };

describe('FromPrice', () => {
  beforeEach(() => {
    vi.mocked(getPublicRates).mockReset();
  });

  it('reads the products of a page in one request and shows each its price', async () => {
    vi.mocked(getPublicRates).mockResolvedValue({
      status: 200,
      headers: new Headers(),
      data: [
        { product: 'mini', rates: [{ dayRate: { amount: '180.00', currency: 'NZD' }, branch }] },
        { product: 'breaker', rates: [] },
      ],
    });

    render(
      <FromPricesProvider slugs={['mini', 'breaker']}>
        <FromPrice slug="mini" />
        <FromPrice slug="breaker" />
      </FromPricesProvider>,
    );

    expect(await screen.findByText('From $180.00 a day')).toBeInTheDocument();
    expect(screen.getByText('Before tax')).toBeInTheDocument();
    expect(screen.getAllByText(/a day/)).toHaveLength(1);
    expect(getPublicRates).toHaveBeenCalledExactlyOnceWith({ product: ['mini', 'breaker'] });
  });

  it('shows a signed-in customer their own price in place of the public one', async () => {
    const answer = (amount: string) => ({
      status: 200 as const,
      headers: new Headers(),
      data: [
        { product: 'mini', rates: [{ dayRate: { amount, currency: 'NZD' as const }, branch }] },
      ],
    });
    vi.mocked(getPublicRates).mockResolvedValue(answer('180.00'));
    vi.mocked(getShopRates).mockResolvedValueOnce(answer('90.00'));

    render(
      <FromPricesProvider slugs={['mini']}>
        <FromPrice slug="mini" />
      </FromPricesProvider>,
    );

    expect(await screen.findByText('From $90.00 a day, your price')).toBeInTheDocument();
    expect(screen.queryByText('From $180.00 a day')).not.toBeInTheDocument();
  });

  it('shows nothing, and no error, when the read fails', async () => {
    vi.mocked(getPublicRates).mockRejectedValue(new Error('down'));

    render(
      <FromPricesProvider slugs={['mini']}>
        <FromPrice slug="mini" />
      </FromPricesProvider>,
    );

    await vi.waitFor(() => expect(getPublicRates).toHaveBeenCalled());
    expect(screen.queryByText(/a day/)).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('asks for nothing when the page has no products', () => {
    render(
      <FromPricesProvider slugs={[]}>
        <FromPrice slug="mini" />
      </FromPricesProvider>,
    );

    expect(getPublicRates).not.toHaveBeenCalled();
  });
});

import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { SiteFooter } from './SiteFooter';
import { SiteHeader } from './SiteHeader';

vi.mock('next/navigation', () => ({ usePathname: () => '/' }));
vi.mock('@/api/endpoints', () => ({
  getShopMe: vi.fn(async () => ({ status: 401, headers: new Headers(), data: {} })),
}));

describe('SiteHeader', () => {
  it('links the brand home and lists the main pages', () => {
    render(<SiteHeader />);

    expect(screen.getByRole('link', { name: 'Mimic Hire' })).toHaveAttribute('href', '/');
    const nav = screen.getByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: 'Equipment' })).toHaveAttribute(
      'href',
      '/equipment',
    );
    expect(within(nav).getByRole('link', { name: 'Branches' })).toHaveAttribute(
      'href',
      '/branches',
    );
  });

  it('offers to sign in until the browser finds a signed-in customer', async () => {
    render(<SiteHeader />);

    const nav = screen.getByRole('navigation', { name: 'Main' });
    expect(await within(nav).findByRole('link', { name: 'Sign in' })).toHaveAttribute(
      'href',
      '/account/sign-in',
    );
  });

  it('lets keyboard users skip to the content', () => {
    render(<SiteHeader />);

    expect(screen.getByRole('link', { name: 'Skip to content' })).toHaveAttribute('href', '#main');
  });
});

describe('SiteFooter', () => {
  it('links the privacy and terms pages', () => {
    render(<SiteFooter />);

    const nav = screen.getByRole('navigation', { name: 'Footer' });
    expect(within(nav).getByRole('link', { name: 'Privacy' })).toHaveAttribute('href', '/privacy');
    expect(within(nav).getByRole('link', { name: 'Terms' })).toHaveAttribute('href', '/terms');
  });

  it('says the company is made up', () => {
    render(<SiteFooter />);

    expect(screen.getByText(/made-up company/)).toBeInTheDocument();
  });
});

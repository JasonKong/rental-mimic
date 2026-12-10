import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import DepositsPage, { metadata as depositsMetadata } from './deposits/page';
import HowHiringWorksPage, { metadata as howMetadata } from './how-hiring-works/page';

describe('the pages that answer questions (M18)', () => {
  it('says how a hire goes, in order', () => {
    render(<HowHiringWorksPage />);

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('How hiring works');
    expect(screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent)).toEqual([
      '1. Choose what you need',
      '2. Book it online',
      '3. Pick it up',
      '4. Return it',
      '5. Pay the balance and get your invoice',
    ]);
    expect(screen.getByRole('link', { name: 'deposits and cancelling' })).toHaveAttribute(
      'href',
      '/deposits',
    );
  });

  it('gives the deposit and hold rules the API applies', () => {
    render(<DepositsPage />);

    const text = document.body.textContent;
    expect(text).toContain('15 minutes');
    expect(text).toContain('20%');
    expect(text).toContain('at least 50');
    expect(text).toContain('30 minutes');
    expect(text).toContain('24 hours before the pickup');
  });

  it('gives each page a canonical path and a title', () => {
    expect(howMetadata.alternates?.canonical).toBe('/how-hiring-works');
    expect(depositsMetadata.alternates?.canonical).toBe('/deposits');
    expect(howMetadata.title).toBe('How hiring works');
  });
});

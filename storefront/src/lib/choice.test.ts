import { describe, expect, it } from 'vitest';
import { listHref, productHrefWith, readListChoice } from './choice';

const choice = { branch: 'auckland', from: '2027-03-02T08:00', to: '2027-03-04T17:00' };

describe('readListChoice', () => {
  it('has a choice only when the branch and both times are there and fit', () => {
    expect(
      readListChoice('?branch=auckland&from=2027-03-02T08:00&to=2027-03-04T17:00').choice,
    ).toEqual(choice);
    expect(readListChoice('?branch=auckland&from=2027-03-02T08:00').choice).toBeNull();
    expect(readListChoice('?branch=Auckland!&from=x&to=y').choice).toBeNull();
    expect(readListChoice('').choice).toBeNull();
  });

  it('reads hideNone', () => {
    expect(readListChoice('?hideNone=1').hideNone).toBe(true);
    expect(readListChoice('?hideNone=0').hideNone).toBe(false);
  });
});

describe('listHref', () => {
  it('keeps the search, goes back to the first page and takes the choice', () => {
    const href = listHref('/search', new URLSearchParams('q=saw&page=3'), choice, true);

    expect(href).toBe(
      '/search?q=saw&branch=auckland&from=2027-03-02T08%3A00&to=2027-03-04T17%3A00&hideNone=1',
    );
  });

  it('drops the choice and hideNone when there is none', () => {
    expect(listHref('/equipment/x', new URLSearchParams('hideNone=1&branch=a'), null, true)).toBe(
      '/equipment/x',
    );
  });
});

describe('productHrefWith', () => {
  it('adds the choice to a product address, and leaves it alone without one', () => {
    expect(productHrefWith('/equipment/a/b', null)).toBe('/equipment/a/b');
    expect(productHrefWith('/equipment/a/b', choice)).toBe(
      '/equipment/a/b?branch=auckland&from=2027-03-02T08%3A00&to=2027-03-04T17%3A00',
    );
  });
});

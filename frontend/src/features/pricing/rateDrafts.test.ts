import { describe, expect, it } from 'vitest';
import {
  amountExample,
  canonicalAmount,
  checkDraft,
  countChanges,
  draftOf,
  isChanged,
  rateErrorsFrom,
  toRateInput,
  type RateDraft,
} from './rateDrafts';

const excavator: RateDraft = {
  halfDayRate: '',
  dayRate: '160.00',
  weekRate: '640.00',
  monthRate: '1920.00',
  weekendRate: '',
  longTermRate: '',
  minimumCharge: '0.00',
};

describe('rate drafts', () => {
  it.each([
    ['180', '180.00'],
    [' 180.5 ', '180.50'],
    ['0180.05', '180.05'],
    ['0', '0.00'],
    ['00.5', '0.50'],
    ['1.234', '1.234'],
    ['abc', 'abc'],
  ])('writes %s as %s', (text, expected) => {
    expect(canonicalAmount(text)).toBe(expected);
  });

  it('starts from the saved rates, or blank for a product the list does not price', () => {
    expect(
      draftOf({
        halfDayRate: null,
        dayRate: '160.00',
        weekRate: '640.00',
        monthRate: '1920.00',
        weekendRate: null,
        longTermRate: null,
        minimumCharge: '0.00',
      }),
    ).toEqual(excavator);
    expect(draftOf(null)).toEqual({
      halfDayRate: '',
      dayRate: '',
      weekRate: '',
      monthRate: '',
      weekendRate: '',
      longTermRate: '',
      minimumCharge: '',
    });
  });

  it('counts a cell as changed only when its amount differs', () => {
    expect(isChanged({ ...excavator, dayRate: '160' }, excavator, 'dayRate')).toBe(false);
    expect(isChanged({ ...excavator, dayRate: '165' }, excavator, 'dayRate')).toBe(true);
    expect(isChanged({ ...excavator, halfDayRate: '96' }, excavator, 'halfDayRate')).toBe(true);
    expect(
      countChanges(
        { 1: { ...excavator, dayRate: '170', weekRate: '680' }, 2: excavator },
        { 1: excavator, 2: excavator },
      ),
    ).toBe(2);
  });

  it('accepts a complete product or a blank one', () => {
    expect(checkDraft(excavator)).toEqual({});
    expect(checkDraft(draftOf(null))).toEqual({});
    expect(checkDraft({ ...excavator, halfDayRate: '96' })).toEqual({});
    expect(checkDraft({ ...excavator, weekendRate: '320', longTermRate: '1600' })).toEqual({});
  });

  it('asks for every rate but the optional ones once a product has one', () => {
    expect(checkDraft({ ...draftOf(null), dayRate: '160' })).toEqual({
      weekRate: 'Enter an amount.',
      monthRate: 'Enter an amount.',
      minimumCharge: 'Enter an amount.',
    });
  });

  it('checks the amounts', () => {
    expect(
      checkDraft({
        halfDayRate: '0',
        dayRate: '160.001',
        weekRate: '0.00',
        monthRate: '$1920',
        weekendRate: '0',
        longTermRate: '0.00',
        minimumCharge: '0',
      }),
    ).toEqual({
      halfDayRate: 'Use an amount above 0, or leave it empty.',
      dayRate: amountExample,
      weekRate: 'Use an amount above 0.',
      monthRate: amountExample,
      weekendRate: 'Use an amount above 0, or leave it empty.',
      longTermRate: 'Use an amount above 0, or leave it empty.',
    });
  });

  it('sends amounts as the API writes them, and an empty optional rate as null', () => {
    expect(toRateInput(50, { ...excavator, dayRate: ' 165 ' })).toEqual({
      productId: 50,
      halfDayRate: null,
      dayRate: '165.00',
      weekRate: '640.00',
      monthRate: '1920.00',
      weekendRate: null,
      longTermRate: null,
      minimumCharge: '0.00',
    });
    expect(toRateInput(50, { ...excavator, weekendRate: '320' }).weekendRate).toBe('320.00');
    expect(toRateInput(50, { ...excavator, longTermRate: '1600.5' }).longTermRate).toBe('1600.50');
  });

  it("puts the API's errors on the cells of the products that were sent", () => {
    expect(
      rateErrorsFrom(
        {
          'rates[1].halfDayRate': ['A half day costs no more than a day.'],
          'rates[0].productId': ['This product does not exist.'],
          percent: ['Use -50 to 100 percent, to two decimal places.'],
          'rates[9].dayRate': ['Out of range.'],
        },
        [50, 51],
      ),
    ).toEqual({
      cells: { 51: { halfDayRate: 'A half day costs no more than a day.' } },
      other: {
        'rates[0].productId': ['This product does not exist.'],
        percent: ['Use -50 to 100 percent, to two decimal places.'],
        'rates[9].dayRate': ['Out of range.'],
      },
    });
  });
});

import type {
  SettlementResponse,
  CalendarDay,
  HoldResponse,
  Money,
  OrderEventResponse,
  OrderPriceList,
  OrderResponse,
  OrderSummary,
  OrderUnit,
  QuoteResponse,
} from '../../api/model';
import { auckland, harbourBuilders } from '../../test/fixtures';

export const nzd = (amount: string): Money => ({ amount, currency: 'NZD' });

/** North's list, which prices the order and each of its lines. */
const north2026List: OrderPriceList = {
  id: 3,
  name: 'North 2026',
  validFrom: '2026-01-01',
  customerId: null,
};

function unit(assetId: number, assetTag: string): OrderUnit {
  return {
    assetId,
    assetTag,
    assetStatus: 'InService',
    pickedUpAt: null,
    returnedAt: null,
    returnCondition: null,
    returnNote: null,
  };
}

/** Two mini excavators at Auckland for Harbour Builders, reserved, Tuesday to Thursday. */
export const reservedOrder: OrderResponse = {
  id: 500,
  number: 'AKL01-000123',
  status: 'Reserved',
  source: 'BackOffice',
  branch: {
    id: auckland.id,
    code: auckland.code,
    name: auckland.name,
    timeZoneId: auckland.timeZoneId,
  },
  customer: {
    id: harbourBuilders.id,
    code: harbourBuilders.code,
    name: harbourBuilders.name,
    type: harbourBuilders.type,
  },
  pickupAt: '2027-03-02T08:00:00+13:00',
  returnAt: '2027-03-04T17:00:00+13:00',
  actualPickupAt: null,
  actualReturnAt: null,
  quoteValidUntil: '2027-03-15',
  priceList: north2026List,
  currency: 'NZD',
  discountPercent: 12.5,
  taxRate: 0.15,
  lines: [
    {
      id: 900,
      productId: 50,
      sku: 'EXC-17',
      productName: 'Mini excavator',
      quantity: 2,
      priceList: north2026List,
      rates: {
        halfDayRate: null,
        dayRate: nzd('168.00'),
        weekRate: nzd('672.00'),
        monthRate: nzd('2016.00'),
        minimumCharge: nzd('0.00'),
        weekendRate: null,
        longTermRate: null,
      },
      isHalfDay: false,
      chargeableDays: 3,
      rate: 'Standard',
      units: [{ unit: 'Day', count: 3, rate: nzd('168.00'), amount: nzd('504.00') }],
      rentalCharge: nzd('504.00'),
      minimumChargeApplied: false,
      gross: nzd('1008.00'),
      discount: nzd('126.00'),
      net: nzd('882.00'),
      parts: [
        {
          quantity: 2,
          assetTags: ['EXC-0001', 'EXC-0002'],
          returnedAt: null,
          isHalfDay: false,
          chargeableDays: 3,
          rate: 'Standard',
          units: [{ unit: 'Day', count: 3, rate: nzd('168.00'), amount: nzd('504.00') }],
          rentalCharge: nzd('504.00'),
          minimumChargeApplied: false,
          gross: nzd('1008.00'),
        },
      ],
      assets: [unit(70, 'EXC-0001'), unit(71, 'EXC-0002')],
    },
  ],
  gross: nzd('1008.00'),
  discount: nzd('126.00'),
  subtotal: nzd('882.00'),
  tax: nzd('132.30'),
  total: nzd('1014.30'),
  notes: 'Deliver to the site gate before 09:00.',
  allowedActions: ['Edit', 'CheckOut', 'Cancel'],
  createdAt: '2027-02-25T10:15:00+13:00',
  version: 'AAAAAAAAG9E=',
};

/** The same order before it was confirmed. */
export const quoteOrder: OrderResponse = {
  ...reservedOrder,
  status: 'Quote',
  lines: reservedOrder.lines.map((line) => ({ ...line, assets: [] })),
  allowedActions: ['Edit', 'Confirm', 'Cancel'],
};

/** The same order back on Thursday afternoon, one unit damaged. */
export const returnedOrder: OrderResponse = {
  ...reservedOrder,
  status: 'Returned',
  actualPickupAt: '2027-03-02T08:20:00+13:00',
  actualReturnAt: '2027-03-04T15:45:00+13:00',
  lines: reservedOrder.lines.map((line) => ({
    ...line,
    assets: [
      {
        ...unit(70, 'EXC-0001'),
        pickedUpAt: '2027-03-02T08:20:00+13:00',
        returnedAt: '2027-03-04T15:45:00+13:00',
        returnCondition: 'Good',
      },
      {
        ...unit(71, 'EXC-0002'),
        assetStatus: 'UnderRepair',
        pickedUpAt: '2027-03-02T08:20:00+13:00',
        returnedAt: '2027-03-04T15:45:00+13:00',
        returnCondition: 'Damaged',
        returnNote: 'Cracked side mirror',
      },
    ],
  })),
  allowedActions: ['Close'],
};

export const reservedEvents: OrderEventResponse[] = [
  {
    id: 1,
    type: 'Created',
    fromStatus: null,
    toStatus: 'Quote',
    at: '2027-02-25T10:15:00+13:00',
    by: 3,
    byName: 'Sam Staff',
    byCustomer: false,
    data: { total: nzd('1014.30') },
  },
  {
    id: 2,
    type: 'Confirmed',
    fromStatus: 'Quote',
    toStatus: 'Reserved',
    at: '2027-02-26T09:00:00+13:00',
    by: 3,
    byName: 'Sam Staff',
    byCustomer: false,
    data: { total: nzd('1014.30'), units: ['EXC-0001', 'EXC-0002'] },
  },
];

export function orderSummaryOf(order: OrderResponse): OrderSummary {
  return {
    id: order.id,
    number: order.number,
    status: order.status,
    source: order.source,
    branchId: order.branch.id,
    branchCode: order.branch.code,
    customerId: order.customer.id,
    customerCode: order.customer.code,
    customerName: order.customer.name,
    pickupAt: order.pickupAt,
    returnAt: order.returnAt,
    quoteValidUntil: order.quoteValidUntil,
    total: order.total,
  };
}

/** The same order checked out on Tuesday morning. */
export const onRentOrder: OrderResponse = {
  ...reservedOrder,
  status: 'OnRent',
  actualPickupAt: '2027-03-02T08:20:00+13:00',
  lines: reservedOrder.lines.map((line) => ({
    ...line,
    assets: line.assets.map((asset) => ({ ...asset, pickedUpAt: '2027-03-02T08:20:00+13:00' })),
  })),
  allowedActions: ['CheckIn'],
  version: 'AAAAAAAAG9K=',
};

/** The same order on Wednesday afternoon: EXC-0001 came back at noon, EXC-0002 is still out. */
export const partlyReturnedOrder: OrderResponse = {
  ...onRentOrder,
  lines: onRentOrder.lines.map((line) => ({
    ...line,
    gross: nzd('840.00'),
    discount: nzd('105.00'),
    net: nzd('735.00'),
    parts: [
      {
        quantity: 1,
        assetTags: ['EXC-0001'],
        returnedAt: '2027-03-03T12:00:00+13:00',
        isHalfDay: false,
        chargeableDays: 2,
        rate: 'Standard',
        units: [{ unit: 'Day', count: 2, rate: nzd('168.00'), amount: nzd('336.00') }],
        rentalCharge: nzd('336.00'),
        minimumChargeApplied: false,
        gross: nzd('336.00'),
      },
      { ...line.parts[0]!, quantity: 1, assetTags: ['EXC-0002'], gross: nzd('504.00') },
    ],
    assets: line.assets.map((asset, index) =>
      index === 0
        ? { ...asset, returnedAt: '2027-03-03T12:00:00+13:00', returnCondition: 'Good' }
        : asset,
    ),
  })),
  gross: nzd('840.00'),
  discount: nzd('105.00'),
  subtotal: nzd('735.00'),
  tax: nzd('110.25'),
  total: nzd('845.25'),
  version: 'AAAAAAAAG9P=',
};

/** What POST /api/pricing/quote answers for the reserved order's draft. */
export const orderQuote: QuoteResponse = {
  branchId: reservedOrder.branch.id,
  branchCode: reservedOrder.branch.code,
  branchName: reservedOrder.branch.name,
  pickupAt: reservedOrder.pickupAt,
  returnAt: reservedOrder.returnAt,
  customerId: reservedOrder.customer.id,
  customerCode: reservedOrder.customer.code,
  customerName: reservedOrder.customer.name,
  discountPercent: reservedOrder.discountPercent,
  currency: 'NZD',
  taxRate: reservedOrder.taxRate,
  priceList: { ...reservedOrder.priceList, regionId: 1 },
  lines: reservedOrder.lines.map((line) => ({
    productId: line.productId,
    sku: line.sku,
    productName: line.productName,
    quantity: line.quantity,
    priceList: { ...line.priceList, regionId: line.priceList.customerId === null ? 1 : null },
    isHalfDay: line.isHalfDay,
    chargeableDays: line.chargeableDays,
    rate: line.rate,
    units: line.units,
    rentalCharge: line.rentalCharge,
    minimumCharge: line.rates.minimumCharge,
    minimumChargeApplied: line.minimumChargeApplied,
    gross: line.gross,
    discount: line.discount,
    net: line.net,
  })),
  gross: reservedOrder.gross,
  discount: reservedOrder.discount,
  subtotal: reservedOrder.subtotal,
  tax: reservedOrder.tax,
  total: reservedOrder.total,
};

/** Two mini excavators held at Auckland until 8:15 am. */
export const excavatorHold: HoldResponse = {
  groupId: '0195a1b2-0000-7000-8000-000000000001',
  branchId: reservedOrder.branch.id,
  productId: 50,
  startAt: reservedOrder.pickupAt,
  endAt: reservedOrder.returnAt,
  blockedUntil: '2027-03-04T18:30:00+13:00',
  expiresAt: '2027-03-01T08:15:00+13:00',
  assets: [
    { assetId: 70, assetTag: 'EXC-0001' },
    { assetId: 71, assetTag: 'EXC-0002' },
  ],
};

/** Auckland open Tuesday to Thursday, 7:30 am to 5 pm. */
export const openTuesdayToThursday: CalendarDay[] = ['2027-03-02', '2027-03-03', '2027-03-04'].map(
  (date) => ({
    date,
    isOpen: true,
    opensAt: '07:30:00',
    closesAt: '17:00:00',
    closureReason: null,
  }),
);

/** The money of the returned order: 621.00 to pay, nothing taken yet (M16). */
export const owingSettlement: SettlementResponse = {
  orderId: 500,
  orderNumber: 'AKL01-000123',
  status: 'Returned',
  orderTotal: nzd('621.00'),
  charges: [],
  chargesTotal: nzd('0.00'),
  deposit: null,
  payments: [],
  taken: nzd('0.00'),
  givenBack: nzd('0.00'),
  balance: nzd('621.00'),
  credited: nzd('0.00'),
  writtenOff: nzd('0.00'),
  debited: nzd('0.00'),
  invoiceNumber: null,
  canWriteOff: false,
  version: 'v1',
};

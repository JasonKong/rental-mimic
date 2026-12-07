import type { BoardOrder, BranchBoard } from '../../api/model';
import { auckland, harbourBuilders } from '../../test/fixtures';
import { nzd } from '../orders/orderTestData';

function boardOrder(
  order: Partial<BoardOrder> & Pick<BoardOrder, 'id' | 'number' | 'status'>,
): BoardOrder {
  return {
    source: 'BackOffice',
    customerId: harbourBuilders.id,
    customerCode: harbourBuilders.code,
    customerName: harbourBuilders.name,
    pickupAt: '2027-03-01T08:30:00+13:00',
    returnAt: '2027-03-03T16:00:00+13:00',
    quoteValidUntil: '2027-03-15',
    total: nzd('621.00'),
    units: [],
    ...order,
  };
}

/** Auckland on Monday 1 March 2027, read at 10 pm: something in every section. */
export const aucklandBoard: BranchBoard = {
  branch: {
    id: auckland.id,
    code: auckland.code,
    name: auckland.name,
    timeZoneId: auckland.timeZoneId,
  },
  date: '2027-03-01',
  at: '2027-03-01T22:00:00+13:00',
  pickups: [
    boardOrder({ id: 501, number: 'AKL01-000124', status: 'Reserved', units: ['EXC-0003'] }),
  ],
  returns: [
    boardOrder({
      id: 502,
      number: 'AKL01-000125',
      status: 'OnRent',
      pickupAt: '2027-02-26T08:30:00+13:00',
      returnAt: '2027-03-01T23:00:00+13:00',
      units: ['SCL-0001', 'SCL-0002'],
    }),
  ],
  overdue: [
    boardOrder({
      id: 503,
      number: 'AKL01-000126',
      status: 'OnRent',
      pickupAt: '2027-02-25T08:30:00+13:00',
      returnAt: '2027-02-28T16:00:00+13:00',
      units: ['EXC-0001'],
    }),
  ],
  expiringQuotes: [
    boardOrder({
      id: 504,
      number: 'AKL01-000127',
      status: 'Quote',
      pickupAt: '2027-03-08T08:30:00+13:00',
      quoteValidUntil: '2027-03-03',
      total: nzd('1014.30'),
    }),
  ],
  conflicts: [
    {
      kind: 'Overdue',
      assetId: 70,
      assetTag: 'EXC-0001',
      assetStatus: 'InService',
      orderId: 503,
      orderNumber: 'AKL01-000126',
      next: {
        kind: 'Order',
        startAt: '2027-03-02T08:30:00+13:00',
        endAt: '2027-03-03T16:00:00+13:00',
        orderId: 505,
        orderNumber: 'AKL01-000128',
      },
    },
    {
      kind: 'OutOfService',
      assetId: 72,
      assetTag: 'EXC-0003',
      assetStatus: 'UnderRepair',
      orderId: 501,
      orderNumber: 'AKL01-000124',
      next: null,
    },
  ],
  transfersToDispatch: [
    {
      id: 601,
      number: 'TRF-00012',
      status: 'Requested',
      fromCode: 'AKL01',
      fromName: 'Auckland',
      toCode: 'HLZ01',
      toName: 'Hamilton',
      dispatchAt: '2027-03-01T09:00:00+13:00',
      arriveAt: '2027-03-02T12:00:00+13:00',
      units: ['EXC-0004', 'EXC-0005'],
    },
  ],
  transfersInTransit: [
    {
      id: 602,
      number: 'TRF-00013',
      status: 'InTransit',
      fromCode: 'HLZ01',
      fromName: 'Hamilton',
      toCode: 'AKL01',
      toName: 'Auckland',
      dispatchAt: '2027-02-26T15:00:00+13:00',
      arriveAt: '2027-03-02T10:00:00+13:00',
      units: ['LDR-0002'],
    },
  ],
};

/** A quiet day: nothing in any section. */
export const emptyBoard: BranchBoard = {
  ...aucklandBoard,
  pickups: [],
  returns: [],
  overdue: [],
  expiringQuotes: [],
  conflicts: [],
  transfersToDispatch: [],
  transfersInTransit: [],
};

import type {
  BranchSummary,
  TransferCandidate,
  TransferResponse,
  TransferSummary,
} from '../../api/model';
import { auckland, australia, hamilton, miniExcavator, summaryOf } from '../../test/fixtures';

export const openHamilton: BranchSummary = { ...hamilton, isActive: true };

export const sydney: BranchSummary = {
  id: 40,
  code: 'SYD01',
  name: 'Sydney',
  regionId: australia.id,
  regionName: 'Australia',
  city: 'Sydney',
  timeZoneId: 'Australia/Sydney',
  isActive: true,
};

export const branchList = {
  items: [summaryOf(auckland), openHamilton, sydney],
  page: 1,
  pageSize: 100,
  total: 3,
};

/** Auckland's first mini excavator to Hamilton, sent on Tuesday at 9 am and due on Wednesday at noon. */
export const requestedTransfer: TransferResponse = {
  id: 700,
  number: 'TRF-00012',
  status: 'Requested',
  from: {
    id: auckland.id,
    code: auckland.code,
    name: auckland.name,
    timeZoneId: auckland.timeZoneId,
  },
  to: {
    id: hamilton.id,
    code: hamilton.code,
    name: hamilton.name,
    timeZoneId: hamilton.timeZoneId,
  },
  dispatchAt: '2027-03-02T09:00:00+13:00',
  arriveAt: '2027-03-03T12:00:00+13:00',
  dispatchedAt: null,
  dispatchedBy: null,
  receivedAt: null,
  receivedBy: null,
  cancelledAt: null,
  cancelledBy: null,
  cancelReason: null,
  note: 'For the Hamilton job',
  units: [
    {
      assetId: 70,
      assetTag: 'EXC-0001',
      productId: miniExcavator.id,
      sku: miniExcavator.sku,
      productName: miniExcavator.name,
      status: 'InService',
    },
  ],
  allowedActions: ['Dispatch', 'Cancel'],
  version: 'AAAAAAAAC1E=',
};

export const inTransitTransfer: TransferResponse = {
  ...requestedTransfer,
  status: 'InTransit',
  dispatchedAt: '2027-03-02T08:45:00+13:00',
  dispatchedBy: { id: 3, name: 'Sam Staff' },
  allowedActions: [],
  version: 'AAAAAAAAC1F=',
};

export function summaryOfTransfer(transfer: TransferResponse): TransferSummary {
  const { id, number, status, from, to, dispatchAt, arriveAt } = transfer;
  return { id, number, status, from, to, dispatchAt, arriveAt, units: transfer.units.length };
}

/** Auckland's mini excavators at Tuesday 9 am: the first can go, the second is on an order. */
export const candidates: TransferCandidate[] = [
  { assetId: 70, assetTag: 'EXC-0001', status: 'InService', canGo: true, blockedBy: null },
  {
    assetId: 71,
    assetTag: 'EXC-0002',
    status: 'InService',
    canGo: false,
    blockedBy: {
      kind: 'Order',
      startAt: '2027-03-02T08:00:00+13:00',
      blockedUntil: '2027-03-04T18:30:00+13:00',
    },
  },
];

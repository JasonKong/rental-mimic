import type {
  BranchResponse,
  BranchSummary,
  ClosureResponse,
  MeResponse,
  RegionResponse,
  WeekHours,
} from '../api/model';

export const north: RegionResponse = {
  id: 1,
  code: 'NTH',
  name: 'North',
  currency: 'NZD',
  taxRate: 0.15,
  branchCount: 2,
};

export const australia: RegionResponse = {
  id: 4,
  code: 'AUS',
  name: 'Australia',
  currency: 'AUD',
  taxRate: 0.1,
  branchCount: 1,
};

export const auckland: BranchResponse = {
  id: 10,
  code: 'AKL01',
  name: 'Auckland',
  regionId: 1,
  regionCode: 'NTH',
  regionName: 'North',
  currency: 'NZD',
  timeZoneId: 'Pacific/Auckland',
  addressLine: '1 Example Road',
  city: 'Auckland',
  postcode: '1010',
  phone: '09 000 0000',
  isActive: true,
  version: 'AAAAAAAAB9E=',
};

export const admin: MeResponse = {
  id: 1,
  email: 'admin@example.test',
  displayName: 'Avery Admin',
  role: 'Admin',
  homeBranchId: null,
  regionId: null,
};

export const northManager: MeResponse = {
  id: 2,
  email: 'north.manager@example.test',
  displayName: 'Noa North',
  role: 'RegionManager',
  homeBranchId: null,
  regionId: north.id,
};

export const aucklandStaff: MeResponse = {
  id: 3,
  email: 'akl.staff@example.test',
  displayName: 'Sam Staff',
  role: 'Staff',
  homeBranchId: auckland.id,
  regionId: null,
};

export const australiaManager: MeResponse = {
  id: 4,
  email: 'aus.manager@example.test',
  displayName: 'Ari Australia',
  role: 'RegionManager',
  homeBranchId: null,
  regionId: australia.id,
};

export const hamilton: BranchSummary = {
  id: 11,
  code: 'HLZ01',
  name: 'Hamilton',
  regionId: north.id,
  regionName: 'North',
  city: 'Hamilton',
  timeZoneId: 'Pacific/Auckland',
  isActive: false,
};

export function summaryOf(branch: BranchResponse): BranchSummary {
  const { id, code, name, regionId, regionName, city, timeZoneId, isActive } = branch;
  return { id, code, name, regionId, regionName, city, timeZoneId, isActive };
}

/** Weekdays 07:30 to 17:00 and Saturday morning; closed on Sunday. */
export const standardWeek: WeekHours = {
  days: [
    ...(['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday'] as const).map((dayOfWeek) => ({
      dayOfWeek,
      opensAt: '07:30:00',
      closesAt: '17:00:00',
    })),
    { dayOfWeek: 'Saturday', opensAt: '08:00:00', closesAt: '12:00:00' },
  ],
};

export const anniversaryDay: ClosureResponse = {
  id: 100,
  branchId: auckland.id,
  date: '2027-01-25',
  reason: 'Anniversary Day',
};

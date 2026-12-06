import type { BranchResponse, MeResponse, RegionResponse } from '../api/model';

export const north: RegionResponse = {
  id: 1,
  code: 'NTH',
  name: 'North',
  currency: 'NZD',
  taxRate: 0.15,
  branchCount: 2,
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

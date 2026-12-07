import type { UserResponse, UserSummary } from '../../api/model';
import { admin, auckland, north } from '../../test/fixtures';

/** Sam, Auckland staff, as an admin sees them. */
export const samStaff: UserResponse = {
  id: 3,
  email: 'akl.staff@example.test',
  displayName: 'Sam Staff',
  role: 'Staff',
  homeBranchId: auckland.id,
  homeBranchCode: auckland.code,
  regionId: null,
  regionName: null,
  isActive: true,
  twoFactorEnabled: false,
  isLockedOut: false,
  version: '7c1a2b3c-0000-4000-8000-000000000003',
};

/** The signed-in admin's own user. */
export const adminUser: UserResponse = {
  id: admin.id,
  email: admin.email,
  displayName: admin.displayName,
  role: 'Admin',
  homeBranchId: null,
  homeBranchCode: null,
  regionId: null,
  regionName: null,
  isActive: true,
  twoFactorEnabled: true,
  isLockedOut: false,
  version: '7c1a2b3c-0000-4000-8000-000000000001',
};

export const noaManager: UserSummary = {
  id: 2,
  email: 'north.manager@example.test',
  displayName: 'Noa North',
  role: 'RegionManager',
  homeBranchId: null,
  homeBranchCode: null,
  regionId: north.id,
  regionName: north.name,
  isActive: false,
  twoFactorEnabled: true,
};

export function userSummaryOf(user: UserResponse): UserSummary {
  return {
    id: user.id,
    email: user.email,
    displayName: user.displayName,
    role: user.role,
    homeBranchId: user.homeBranchId,
    homeBranchCode: user.homeBranchCode,
    regionId: user.regionId,
    regionName: user.regionName,
    isActive: user.isActive,
    twoFactorEnabled: user.twoFactorEnabled,
  };
}

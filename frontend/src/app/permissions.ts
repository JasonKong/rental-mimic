import type { MeResponse } from '../api/model';

/**
 * What the signed-in user may change, mirroring BranchScopeRules in the API. The UI uses it
 * only to hide or disable what the user cannot do; the API checks every request again.
 * Reading branches and regions is open to every signed-in user.
 */
export function isAdmin(me: MeResponse): boolean {
  return me.role === 'Admin';
}

/** The management reports: admins and region managers (the API refuses staff). */
export function canReadReports(me: MeResponse): boolean {
  return me.role === 'Admin' || me.role === 'RegionManager';
}

/** Locking and unlocking a customer's online login: admins and region managers, of any region. */
export function canManageCustomerLogins(me: MeResponse): boolean {
  return me.role === 'Admin' || me.role === 'RegionManager';
}

/** Opening hours and closures of a branch: admins, and the manager of the branch's region. */
export function canManageBranch(me: MeResponse, branch: { regionId: number }): boolean {
  return canManageRegion(me, branch.regionId);
}

/** Closures for every branch of a region: admins, and that region's manager. */
export function canManageRegion(me: MeResponse, regionId: number): boolean {
  switch (me.role) {
    case 'Admin':
      return true;
    case 'RegionManager':
      return me.regionId === regionId;
    default:
      return false;
  }
}

/** Holds and orders at a branch: admins anywhere, region managers in their region, staff at home. */
export function canWorkAt(me: MeResponse, branch: { id: number; regionId: number }): boolean {
  switch (me.role) {
    case 'Admin':
      return true;
    case 'RegionManager':
      return me.regionId === branch.regionId;
    default:
      return me.homeBranchId === branch.id;
  }
}

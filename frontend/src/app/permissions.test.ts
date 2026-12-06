import { describe, expect, it } from 'vitest';
import { admin, auckland, aucklandStaff, hamilton, north, northManager } from '../test/fixtures';
import { canManageBranch, canManageRegion, canWorkAt, isAdmin } from './permissions';

const inNorth = { regionId: north.id };
const elsewhere = { regionId: north.id + 1 };

describe('permissions', () => {
  it('lets an admin manage every branch and region', () => {
    expect(isAdmin(admin)).toBe(true);
    expect(canManageBranch(admin, inNorth)).toBe(true);
    expect(canManageBranch(admin, elsewhere)).toBe(true);
    expect(canManageRegion(admin, elsewhere.regionId)).toBe(true);
  });

  it('lets a region manager manage their own region only', () => {
    expect(isAdmin(northManager)).toBe(false);
    expect(canManageBranch(northManager, inNorth)).toBe(true);
    expect(canManageBranch(northManager, elsewhere)).toBe(false);
    expect(canManageRegion(northManager, north.id)).toBe(true);
    expect(canManageRegion(northManager, elsewhere.regionId)).toBe(false);
  });

  it('lets staff manage nothing, not even their home branch', () => {
    expect(isAdmin(aucklandStaff)).toBe(false);
    expect(canManageBranch(aucklandStaff, inNorth)).toBe(false);
    expect(canManageRegion(aucklandStaff, north.id)).toBe(false);
  });

  it('lets staff work at their home branch, region managers in their region, admins anywhere', () => {
    const away = { id: 99, regionId: north.id + 1 };
    expect([auckland, hamilton, away].map((branch) => canWorkAt(admin, branch))).toEqual([
      true,
      true,
      true,
    ]);
    expect([auckland, hamilton, away].map((branch) => canWorkAt(northManager, branch))).toEqual([
      true,
      true,
      false,
    ]);
    expect([auckland, hamilton, away].map((branch) => canWorkAt(aucklandStaff, branch))).toEqual([
      true,
      false,
      false,
    ]);
  });
});

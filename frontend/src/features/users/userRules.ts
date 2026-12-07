import type { QueryClient } from '@tanstack/react-query';
import type { FormRule } from 'antd';
import { getGetMeQueryKey } from '../../api/endpoints/auth/auth';
import { getGetUserQueryKey, getListUsersQueryKey } from '../../api/endpoints/users/users';
import { UserRole, type UserResponse } from '../../api/model';
import { requiredText } from '../../app/formRules';
import { roleLabels } from '../../app/session';

export const roleOptions = Object.values(UserRole).map((role) => ({
  value: role,
  label: roleLabels[role],
}));

/** The API's password rules, so the form says them before the API does. */
export const passwordHint =
  'At least 10 characters, with a capital letter, a small letter and a digit.';

export const passwordRules: FormRule[] = [
  { required: true, message: 'Enter a password.' },
  { min: 10, message: 'Use at least 10 characters.' },
];

export const userRules = {
  email: [
    { required: true, whitespace: true, message: 'Enter an email address.' },
    { type: 'email', message: 'Enter an email address such as name@example.com.' },
    { max: 256, message: 'Use at most 256 characters.' },
  ] satisfies FormRule[],
  displayName: requiredText('Enter a name.', 100),
  role: [
    { required: true, message: 'Choose admin, region manager or staff.' },
  ] satisfies FormRule[],
  homeBranchId: [{ required: true, message: 'Choose a home branch.' }] satisfies FormRule[],
  regionId: [{ required: true, message: 'Choose a region.' }] satisfies FormRule[],
};

/** Staff work at a home branch, region managers manage a region, admins have neither. */
export function placeFor(role: UserRole, homeBranchId?: number | null, regionId?: number | null) {
  return {
    homeBranchId: role === 'Staff' ? (homeBranchId ?? null) : null,
    regionId: role === 'RegionManager' ? (regionId ?? null) : null,
  };
}

/** Where a user works, for a table or a heading: "AKL01", "North", or nothing for an admin. */
export function placeOf(user: {
  homeBranchCode: string | null;
  regionName: string | null;
}): string {
  return user.homeBranchCode ?? user.regionName ?? '';
}

/**
 * After a user is saved: their page, every user list, and the session when it is the signed-in
 * user's own, whose name the header shows.
 */
export function afterUserSaved(queryClient: QueryClient, saved: UserResponse, meId: number) {
  queryClient.setQueryData(getGetUserQueryKey(saved.id), saved);
  void queryClient.invalidateQueries({ queryKey: getListUsersQueryKey() });
  if (saved.id === meId) {
    void queryClient.invalidateQueries({ queryKey: getGetMeQueryKey() });
  }
}

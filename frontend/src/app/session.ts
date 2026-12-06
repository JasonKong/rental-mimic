import { createContext, useContext } from 'react';
import type { MeResponse, UserRole } from '../api/model';

export const SessionContext = createContext<MeResponse | null>(null);

/** The signed-in user. Only for components below RequireSession. */
export function useSession(): MeResponse {
  const me = useContext(SessionContext);
  if (!me) {
    throw new Error('useSession is only available below RequireSession.');
  }

  return me;
}

export const roleLabels: Record<UserRole, string> = {
  Admin: 'Admin',
  RegionManager: 'Region manager',
  Staff: 'Staff',
};

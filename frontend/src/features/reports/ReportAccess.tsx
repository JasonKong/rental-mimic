import { Result } from 'antd';
import type { ReactNode } from 'react';
import { canReadReports } from '../../app/permissions';
import { useSession } from '../../app/session';

/** Reports are for region managers and admins; staff who open the address get this instead. */
export function ReportAccess({ children }: { children: ReactNode }) {
  const me = useSession();
  return canReadReports(me) ? (
    children
  ) : (
    <Result status="403" title="Reports are for region managers and admins." />
  );
}

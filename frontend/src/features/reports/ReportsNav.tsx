import { Flex } from 'antd';
import { NavLink, useLocation } from 'react-router';

const reports = [
  { path: '/reports/utilisation', label: 'Utilisation' },
  { path: '/reports/revenue', label: 'Revenue' },
  { path: '/reports/receivables', label: 'Receivables' },
  { path: '/reports/repairs', label: 'Repairs' },
];

/** The reports, one link each; the current one keeps the branch and period in the address. */
export function ReportsNav() {
  const { search } = useLocation();
  return (
    <Flex component="nav" aria-label="Reports" gap="large" style={{ marginBottom: 16 }}>
      {reports.map((report) => (
        <NavLink
          key={report.path}
          to={{ pathname: report.path, search }}
          style={({ isActive }) => ({ fontWeight: isActive ? 600 : 400 })}
        >
          {report.label}
        </NavLink>
      ))}
    </Flex>
  );
}

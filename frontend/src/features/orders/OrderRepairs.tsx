import { Typography } from 'antd';
import { Link } from 'react-router';
import type { RepairResponse } from '../../api/model';

/** The repairs this order's check-in opened (M20), each linking to its branch's repairs. */
export function OrderRepairs({ repairs }: { repairs: RepairResponse[] }) {
  return (
    <ul>
      {repairs.map((repair) => (
        <li key={repair.id}>
          {repair.assetTag}: {repair.description}{' '}
          <Link to={`/branches/${repair.branchId}?tab=repairs`}>
            {repair.status === 'Open' ? 'Under repair' : repair.outcome}
          </Link>
          {repair.closingNote && (
            <Typography.Text type="secondary"> ({repair.closingNote})</Typography.Text>
          )}
        </li>
      ))}
    </ul>
  );
}

import { Card, Descriptions, Typography } from 'antd';
import { useGetBranch } from '../api/endpoints/branches/branches';
import { useGetRegion } from '../api/endpoints/regions/regions';
import { roleLabels, useSession } from './session';

/** Who is signed in and where they can act. */
export function HomePage() {
  const me = useSession();
  const branch = useGetBranch(me.homeBranchId ?? 0, {
    query: { enabled: me.homeBranchId != null },
  });
  const region = useGetRegion(me.regionId ?? 0, { query: { enabled: me.regionId != null } });

  const scope =
    me.role === 'Admin'
      ? 'Every branch'
      : me.role === 'RegionManager'
        ? `Branches in ${region.data?.name ?? '…'}`
        : branch.data
          ? `${branch.data.name} (${branch.data.code})`
          : '…';

  return (
    <Card>
      <Typography.Title level={3}>Welcome, {me.displayName}</Typography.Title>
      <Descriptions
        column={1}
        items={[
          { key: 'email', label: 'Email', children: me.email },
          { key: 'role', label: 'Role', children: roleLabels[me.role] },
          { key: 'scope', label: 'Works with', children: scope },
        ]}
      />
    </Card>
  );
}

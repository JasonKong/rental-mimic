import { Card, Flex, Skeleton, Tabs, Tag, Typography } from 'antd';
import { Link, useParams, useSearchParams } from 'react-router';
import { useGetBranch } from '../../api/endpoints/branches/branches';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { BranchDetailsTab } from './BranchDetailsTab';
import { ClosuresTab } from './ClosuresTab';
import { OpeningHoursTab } from './OpeningHoursTab';
import { RepairsTab } from './RepairsTab';
import { ServiceDueTab } from './ServiceDueTab';

const tabs = ['details', 'hours', 'closures', 'service', 'repairs'];

/** One branch: its details, opening hours, closures, the units due for service and the repairs, with the open tab kept in the URL. */
export function BranchPage() {
  const { id } = useParams();
  if (id === undefined || !/^[1-9][0-9]{0,8}$/.test(id)) {
    return <NotFoundPage />;
  }

  return <Branch key={id} id={Number(id)} />;
}

function Branch({ id }: { id: number }) {
  const branch = useGetBranch(id, { query: { meta: { handlesErrors: true } } });
  const [searchParams, setSearchParams] = useSearchParams();
  const asked = searchParams.get('tab');
  const tab = asked !== null && tabs.includes(asked) ? asked : 'details';

  if (branch.isPending) {
    return <Skeleton active />;
  }

  if (branch.isError) {
    return <ErrorResult error={branch.error} />;
  }

  const data = branch.data;
  return (
    <Card>
      <Link to="/branches">All branches</Link>
      <Flex align="center" gap="small">
        <Typography.Title level={3}>
          {data.code} {data.name}
        </Typography.Title>
        {!data.isActive && <Tag>Inactive</Tag>}
      </Flex>
      <Typography.Paragraph type="secondary">
        {data.regionName} region, {data.currency}, {data.timeZoneId}
      </Typography.Paragraph>
      <Tabs
        activeKey={tab}
        onChange={(key) =>
          setSearchParams(key === 'details' ? {} : { tab: key }, { replace: true })
        }
        items={[
          { key: 'details', label: 'Details', children: <BranchDetailsTab branch={data} /> },
          { key: 'hours', label: 'Opening hours', children: <OpeningHoursTab branch={data} /> },
          { key: 'closures', label: 'Closures', children: <ClosuresTab branch={data} /> },
          { key: 'service', label: 'Service due', children: <ServiceDueTab branch={data} /> },
          { key: 'repairs', label: 'Repairs', children: <RepairsTab branch={data} /> },
        ]}
      />
    </Card>
  );
}

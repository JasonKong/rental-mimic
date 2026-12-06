import { CopyOutlined } from '@ant-design/icons';
import { Button, Card, Table, Typography } from 'antd';
import { useState } from 'react';
import { Link } from 'react-router';
import { useListPriceLists } from '../../api/endpoints/pricing/pricing';
import type { PriceListSummary } from '../../api/model';
import { formatCalendarDate } from '../../app/format';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { CopyPriceListModal } from './CopyPriceListModal';

/**
 * Every price list: the default lists first, then each region's, newest version first. Everyone
 * reads them; admins start a new version by copying one.
 */
export function PriceListsPage() {
  const me = useSession();
  const lists = useListPriceLists();
  const [copying, setCopying] = useState<PriceListSummary>();

  return (
    <Card>
      <Typography.Title level={3}>Price lists</Typography.Title>
      <Typography.Paragraph type="secondary">
        A branch uses its region&apos;s latest list that has started by the pickup date, or the
        default list when its region has none.
      </Typography.Paragraph>
      <Table<PriceListSummary>
        rowKey="id"
        loading={lists.isFetching}
        dataSource={lists.data}
        pagination={false}
        locale={{ emptyText: 'There are no price lists yet.' }}
        columns={[
          {
            key: 'name',
            title: 'Name',
            render: (_, list) => <Link to={`/price-lists/${list.id}`}>{list.name}</Link>,
          },
          {
            key: 'region',
            title: 'Region',
            render: (_, list) => list.regionName ?? 'Default',
          },
          { key: 'currency', title: 'Currency', dataIndex: 'currency' },
          {
            key: 'validFrom',
            title: 'Valid from',
            render: (_, list) => formatCalendarDate(list.validFrom),
          },
          { key: 'rates', title: 'Products priced', dataIndex: 'rateCount', align: 'right' },
          ...(isAdmin(me)
            ? [
                {
                  key: 'actions',
                  title: '',
                  render: (_: unknown, list: PriceListSummary) => (
                    <Button
                      size="small"
                      icon={<CopyOutlined />}
                      aria-label={`New version of ${list.name}`}
                      onClick={() => setCopying(list)}
                    >
                      New version
                    </Button>
                  ),
                },
              ]
            : []),
        ]}
      />
      {copying && <CopyPriceListModal source={copying} onClose={() => setCopying(undefined)} />}
    </Card>
  );
}

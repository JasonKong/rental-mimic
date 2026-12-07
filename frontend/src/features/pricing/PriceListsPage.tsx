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
 * Every price list: the default lists first, then each region's, then each customer's own lists
 * (M9) in a group of their own, newest version first. Everyone reads them; admins start a new
 * version by copying one.
 */
export function PriceListsPage() {
  const lists = useListPriceLists();
  const [copying, setCopying] = useState<PriceListSummary>();
  const shared = lists.data?.filter((list) => list.customerId === null);
  const customers = lists.data?.filter((list) => list.customerId !== null);

  return (
    <Card>
      <Typography.Title level={3}>Price lists</Typography.Title>
      <Typography.Paragraph type="secondary">
        A branch uses its region&apos;s latest list that has started by the pickup date, or the
        default list when its region has none.
      </Typography.Paragraph>
      <PriceListTable
        lists={shared}
        loading={lists.isFetching}
        owner="region"
        emptyText="There are no price lists yet."
        onCopy={setCopying}
      />
      <Typography.Title level={4} style={{ marginTop: 24 }}>
        Customer lists
      </Typography.Title>
      <Typography.Paragraph type="secondary">
        A customer&apos;s own list, in the branch&apos;s currency, prices the products it lists
        before the regional or default list, without the customer&apos;s discount. Start one on the
        customer&apos;s page.
      </Typography.Paragraph>
      <PriceListTable
        lists={customers}
        loading={lists.isFetching}
        owner="customer"
        emptyText="No customer has its own list yet."
        onCopy={setCopying}
      />
      {copying && <CopyPriceListModal source={copying} onClose={() => setCopying(undefined)} />}
    </Card>
  );
}

/** Price lists in a table, by region or by customer; admins start a new version from a row. */
export function PriceListTable({
  lists,
  loading,
  owner,
  emptyText,
  onCopy,
}: {
  lists: PriceListSummary[] | undefined;
  loading: boolean;
  owner: 'region' | 'customer' | 'none';
  emptyText: string;
  onCopy: (list: PriceListSummary) => void;
}) {
  const me = useSession();
  return (
    <Table<PriceListSummary>
      rowKey="id"
      loading={loading}
      dataSource={lists}
      pagination={false}
      locale={{ emptyText }}
      columns={[
        {
          key: 'name',
          title: 'Name',
          render: (_, list) => <Link to={`/price-lists/${list.id}`}>{list.name}</Link>,
        },
        ...(owner === 'region'
          ? [
              {
                key: 'region',
                title: 'Region',
                render: (_: unknown, list: PriceListSummary) => list.regionName ?? 'Default',
              },
            ]
          : owner === 'customer'
            ? [
                {
                  key: 'customer',
                  title: 'Customer',
                  render: (_: unknown, list: PriceListSummary) => (
                    <Link to={`/customers/${list.customerId}`}>{list.customerName}</Link>
                  ),
                },
              ]
            : []),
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
                    onClick={() => onCopy(list)}
                  >
                    New version
                  </Button>
                ),
              },
            ]
          : []),
      ]}
    />
  );
}

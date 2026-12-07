import { CopyOutlined } from '@ant-design/icons';
import { Button, Card, Flex, Skeleton, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { useGetPriceList } from '../../api/endpoints/pricing/pricing';
import type { PriceListResponse, PriceListRow } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { formatCalendarDate } from '../../app/format';
import { readId } from '../../app/listParams';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { CopyPriceListModal } from './CopyPriceListModal';
import { RateEditor } from './RateEditor';
import { rateFields, rateLabels } from './rateDrafts';

/** One price list: admins edit its rates; everyone else reads them. */
export function PriceListPage() {
  const id = readId(useParams().id ?? null);
  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <PriceList key={id} id={id} />;
}

function PriceList({ id }: { id: number }) {
  const me = useSession();
  const list = useGetPriceList(id, { query: { meta: { handlesErrors: true } } });
  const [copying, setCopying] = useState(false);

  if (list.isPending) {
    return <Skeleton active />;
  }

  if (list.isError) {
    return <ErrorResult error={list.error} />;
  }

  const data = list.data;
  return (
    <Card>
      <Link to="/price-lists">All price lists</Link>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>{data.name}</Typography.Title>
        {isAdmin(me) && (
          <Button icon={<CopyOutlined />} onClick={() => setCopying(true)}>
            New version
          </Button>
        )}
      </Flex>
      <Typography.Paragraph>
        {data.customerId !== null ? (
          <>
            Own list of <Link to={`/customers/${data.customerId}`}>{data.customerName}</Link>
          </>
        ) : data.regionName === null ? (
          'Default list'
        ) : (
          `${data.regionName} region`
        )}
        , {data.currency}, valid from {formatCalendarDate(data.validFrom)}
      </Typography.Paragraph>
      {data.customerId !== null && (
        <Typography.Paragraph type="secondary">
          It prices only the products it lists, before the regional or default list and without the
          customer&apos;s discount. Leave a product empty to price it from those lists.
        </Typography.Paragraph>
      )}
      {isAdmin(me) ? (
        // A new version (saved here, or reloaded after a conflict) starts the grid afresh.
        <RateEditor key={data.version} list={data} />
      ) : (
        <RateTable list={data} />
      )}
      {copying && <CopyPriceListModal source={data} onClose={() => setCopying(false)} />}
    </Card>
  );
}

/** The rates as they are, for everyone but admins. */
function RateTable({ list }: { list: PriceListResponse }) {
  return (
    <>
      <Typography.Paragraph type="secondary">
        Rates are in {list.currency}, without tax. Only an admin can change them.
      </Typography.Paragraph>
      <Table<PriceListRow>
        rowKey="productId"
        size="small"
        dataSource={list.rows}
        pagination={false}
        scroll={{ x: 'max-content' }}
        sticky
        columns={[
          { key: 'sku', title: 'SKU', dataIndex: 'sku' },
          {
            key: 'product',
            title: 'Product',
            render: (_, row) => (
              <>
                {row.productName} {!row.productIsActive && <Tag>Inactive</Tag>}
              </>
            ),
          },
          { key: 'category', title: 'Category', dataIndex: 'categoryName' },
          ...rateFields.map((field) => ({
            key: field,
            title: rateLabels[field],
            align: 'right' as const,
            render: (_: unknown, row: PriceListRow) =>
              row.rates === null
                ? field === 'dayRate'
                  ? 'Not priced'
                  : ''
                : (row.rates[field] ?? ''),
          })),
        ]}
      />
    </>
  );
}

import { EditOutlined, PlusOutlined } from '@ant-design/icons';
import { Button, Card, Flex, Table, Typography } from 'antd';
import { useState } from 'react';
import { Link } from 'react-router';
import { useListRegions } from '../../api/endpoints/regions/regions';
import type { RegionResponse } from '../../api/model';
import { formatRate } from '../../app/format';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { RegionFormModal } from './RegionFormModal';

/** Every region; admins create and edit them. */
export function RegionListPage() {
  const me = useSession();
  const admin = isAdmin(me);
  const regions = useListRegions();
  const [editing, setEditing] = useState<RegionResponse | 'new' | null>(null);

  return (
    <Card>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Regions</Typography.Title>
        {admin && (
          <Button type="primary" icon={<PlusOutlined />} onClick={() => setEditing('new')}>
            New region
          </Button>
        )}
      </Flex>
      <Table<RegionResponse>
        rowKey="id"
        loading={regions.isPending}
        dataSource={regions.data}
        pagination={false}
        columns={[
          { key: 'code', title: 'Code', dataIndex: 'code' },
          { key: 'name', title: 'Name', dataIndex: 'name' },
          { key: 'currency', title: 'Currency', dataIndex: 'currency' },
          { key: 'tax', title: 'Tax rate', render: (_, region) => formatRate(region.taxRate) },
          {
            key: 'branches',
            title: 'Branches',
            render: (_, region) => (
              <Link to={`/branches?regionId=${region.id}`}>{region.branchCount}</Link>
            ),
          },
          ...(admin
            ? [
                {
                  key: 'actions',
                  title: '',
                  render: (_: unknown, region: RegionResponse) => (
                    <Button
                      icon={<EditOutlined />}
                      aria-label={`Edit ${region.name}`}
                      onClick={() => setEditing(region)}
                    >
                      Edit
                    </Button>
                  ),
                },
              ]
            : []),
        ]}
      />
      {editing !== null && (
        <RegionFormModal
          region={editing === 'new' ? undefined : editing}
          onClose={() => setEditing(null)}
        />
      )}
    </Card>
  );
}

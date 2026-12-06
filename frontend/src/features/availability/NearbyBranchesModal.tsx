import { Modal, Table, Typography } from 'antd';
import { Link } from 'react-router';
import { useGetNearbyAvailability } from '../../api/endpoints/availability/availability';
import type { BranchAvailability, ProductAvailability } from '../../api/model';
import { FreeCount } from './FreeCount';

/**
 * The other active branches of the region for the same product and period, most free first,
 * for when the chosen branch has none. Each links to its timeline.
 */
export function NearbyBranchesModal({
  product,
  branchId,
  from,
  to,
  onClose,
}: {
  product: ProductAvailability;
  branchId: number;
  from: string;
  to: string;
  onClose: () => void;
}) {
  const nearby = useGetNearbyAvailability({ productId: product.productId, branchId, from, to });

  return (
    <Modal
      open
      title={`${product.sku} ${product.name} at nearby branches`}
      footer={null}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">
        The other branches of the region, for the same period.
      </Typography.Paragraph>
      <Table<BranchAvailability>
        rowKey="branchId"
        size="small"
        pagination={false}
        loading={nearby.isFetching}
        dataSource={nearby.data}
        locale={{ emptyText: 'The region has no other branch.' }}
        columns={[
          {
            key: 'branch',
            title: 'Branch',
            render: (_, branch) => (
              <Link
                to={`/availability/timeline?branchId=${branch.branchId}&productId=${product.productId}&start=${from.slice(0, 10)}`}
              >
                {`${branch.code} ${branch.name}`}
              </Link>
            ),
          },
          {
            key: 'free',
            title: 'Free',
            render: (_, branch) => <FreeCount free={branch.free} inService={branch.inService} />,
          },
        ]}
      />
    </Modal>
  );
}

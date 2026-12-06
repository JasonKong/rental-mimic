import { Flex, Segmented, Typography } from 'antd';
import { useLocation, useNavigate } from 'react-router';

const views = [
  { value: '/availability', label: 'Search' },
  { value: '/availability/calendar', label: 'Calendar' },
  { value: '/availability/timeline', label: 'Timeline' },
];

/**
 * The title and the switch between the three views. The calendar and the timeline keep the
 * branch and the product, so the user can look at one product in both.
 */
export function AvailabilityHeader({
  branchId,
  productId,
}: {
  branchId?: number;
  productId?: number;
}) {
  const navigate = useNavigate();
  const { pathname } = useLocation();

  const go = (path: string) => {
    const params = new URLSearchParams();
    if (branchId !== undefined) {
      params.set('branchId', String(branchId));
    }

    if (productId !== undefined && path !== '/availability') {
      params.set('productId', String(productId));
    }

    const query = params.toString();
    void navigate(query === '' ? path : `${path}?${query}`);
  };

  return (
    <Flex justify="space-between" align="center" wrap gap="middle">
      <Typography.Title level={3}>Availability</Typography.Title>
      <Segmented aria-label="View" options={views} value={pathname} onChange={go} />
    </Flex>
  );
}

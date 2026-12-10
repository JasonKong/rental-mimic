import {
  AppstoreOutlined,
  AuditOutlined,
  BarChartOutlined,
  CalculatorOutlined,
  CalendarOutlined,
  DollarOutlined,
  FileTextOutlined,
  GlobalOutlined,
  HomeOutlined,
  LogoutOutlined,
  ScheduleOutlined,
  ShopOutlined,
  SwapOutlined,
  TeamOutlined,
  ToolOutlined,
  UserOutlined,
  UsergroupAddOutlined,
} from '@ant-design/icons';
import { useQueryClient } from '@tanstack/react-query';
import { Button, Layout, Menu, Space, Tag, Typography, type MenuProps } from 'antd';
import { Link, Outlet, useLocation, useNavigate } from 'react-router';
import { useLogout } from '../api/endpoints/auth/auth';
import { canReadReports, isAdmin } from './permissions';
import { roleLabels, useSession } from './session';

const navigation: NonNullable<MenuProps['items']> = [
  { key: '/', icon: <HomeOutlined />, label: 'Home' },
  { key: '/orders', icon: <FileTextOutlined />, label: 'Orders' },
  { key: '/transfers', icon: <SwapOutlined />, label: 'Transfers' },
  { key: '/board', icon: <ScheduleOutlined />, label: 'Branch board' },
  { key: '/branches', icon: <ShopOutlined />, label: 'Branches' },
  { key: '/regions', icon: <GlobalOutlined />, label: 'Regions' },
  { key: '/catalogue', icon: <AppstoreOutlined />, label: 'Catalogue' },
  { key: '/assets', icon: <ToolOutlined />, label: 'Assets' },
  { key: '/availability', icon: <CalendarOutlined />, label: 'Availability' },
  { key: '/customers', icon: <TeamOutlined />, label: 'Customers' },
  { key: '/price-lists', icon: <DollarOutlined />, label: 'Price lists' },
  { key: '/quote', icon: <CalculatorOutlined />, label: 'Quote' },
];

/** Region managers and admins read the reports. */
const reportsNavigation: NonNullable<MenuProps['items']> = [
  { key: '/reports', icon: <BarChartOutlined />, label: 'Reports' },
];

/** Only admins manage users and read the audit log. */
const adminNavigation: NonNullable<MenuProps['items']> = [
  { key: '/users', icon: <UsergroupAddOutlined />, label: 'Users' },
  { key: '/audit', icon: <AuditOutlined />, label: 'Audit log' },
];

/** The frame around every signed-in page: sidebar navigation, the user, and sign-out. */
export function AppShell() {
  const me = useSession();
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();
  const logout = useLogout({
    mutation: {
      onSettled: () => {
        queryClient.clear();
        void navigate('/sign-in', { replace: true });
      },
    },
  });
  const selected = '/' + (location.pathname.split('/')[1] ?? '');

  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Layout.Sider breakpoint="lg" collapsedWidth={0} theme="light">
        <Typography.Title level={4} style={{ padding: '16px 24px', margin: 0 }}>
          rental-mimic
        </Typography.Title>
        <Menu
          mode="inline"
          selectedKeys={[selected]}
          items={[
            ...navigation,
            ...(canReadReports(me) ? reportsNavigation : []),
            ...(isAdmin(me) ? adminNavigation : []),
          ]}
          onClick={({ key }) => void navigate(key)}
          aria-label="Main navigation"
        />
      </Layout.Sider>
      <Layout>
        <Layout.Header
          style={{ background: 'transparent', display: 'flex', justifyContent: 'flex-end' }}
        >
          <Space>
            <Link to="/account" aria-label="Your account">
              <Space size={4}>
                <UserOutlined />
                <Typography.Text strong>{me.displayName}</Typography.Text>
              </Space>
            </Link>
            <Tag color="blue">{roleLabels[me.role]}</Tag>
            <Button
              icon={<LogoutOutlined />}
              loading={logout.isPending}
              onClick={() => logout.mutate()}
            >
              Sign out
            </Button>
          </Space>
        </Layout.Header>
        <Layout.Content style={{ padding: 24 }}>
          <Outlet />
        </Layout.Content>
      </Layout>
    </Layout>
  );
}

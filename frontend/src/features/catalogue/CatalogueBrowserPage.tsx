import { PlusOutlined, SettingOutlined } from '@ant-design/icons';
import { keepPreviousData } from '@tanstack/react-query';
import {
  Button,
  Card,
  Col,
  Flex,
  Row,
  Select,
  Skeleton,
  Table,
  Tag,
  Tree,
  Typography,
  type TreeDataNode,
} from 'antd';
import { Link, useSearchParams } from 'react-router';
import { useListCategories, useListProducts } from '../../api/endpoints/catalogue/catalogue';
import type { CategoryTreeNode, ProductSummary } from '../../api/model';
import { DebouncedSearch } from '../../app/DebouncedSearch';
import { pageSizes } from '../../app/listParams';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import {
  readProductFilters,
  sortFrom,
  sortOrderOf,
  toProductListParams,
  writeProductFilters,
  type ProductFilters,
} from './productFilters';

const allCategories = 'all';

const statusOptions = [
  { value: 'true', label: 'Active' },
  { value: 'false', label: 'Inactive' },
];

function toTreeData(categories: CategoryTreeNode[]): TreeDataNode[] {
  return [
    { key: allCategories, title: 'All categories' },
    ...categories.map((top) => ({
      key: String(top.id),
      title: `${top.name} (${top.productCount})`,
      children: top.children.map((sub) => ({
        key: String(sub.id),
        title: `${sub.name} (${sub.productCount})`,
        isLeaf: true,
      })),
    })),
  ];
}

/**
 * The catalogue: a category tree beside the products, searched, sorted and paged on the server.
 * Everything the user picks is kept in the URL.
 */
export function CatalogueBrowserPage() {
  const me = useSession();
  const [searchParams, setSearchParams] = useSearchParams();
  const filters = readProductFilters(searchParams);
  const categories = useListCategories();
  const products = useListProducts(toProductListParams(filters), {
    query: { placeholderData: keepPreviousData },
  });

  /** A new category, search, filter or sort starts again at page 1. */
  const change = (next: Partial<ProductFilters>) =>
    setSearchParams(writeProductFilters({ ...filters, page: 1, ...next }));

  return (
    <Row gutter={[16, 16]}>
      <Col xs={24} lg={7} xl={6}>
        <Card
          title="Categories"
          extra={
            isAdmin(me) && (
              <Link to="/catalogue/categories">
                <Button icon={<SettingOutlined />} size="small">
                  Manage
                </Button>
              </Link>
            )
          }
        >
          {categories.data ? (
            <Tree
              aria-label="Categories"
              defaultExpandAll
              blockNode
              treeData={toTreeData(categories.data)}
              selectedKeys={[
                filters.categoryId === undefined ? allCategories : String(filters.categoryId),
              ]}
              onSelect={([key]) => {
                if (key !== undefined) {
                  change({ categoryId: key === allCategories ? undefined : Number(key) });
                }
              }}
            />
          ) : (
            <Skeleton active />
          )}
        </Card>
      </Col>
      <Col xs={24} lg={17} xl={18}>
        <Card>
          <Flex justify="space-between" align="center">
            <Typography.Title level={3}>Products</Typography.Title>
            {isAdmin(me) && (
              <Link to="/catalogue/products/new">
                <Button type="primary" icon={<PlusOutlined />}>
                  New product
                </Button>
              </Link>
            )}
          </Flex>
          <Flex gap="middle" wrap style={{ marginBottom: 16 }}>
            <DebouncedSearch
              value={filters.q}
              onSearch={(q) => change({ q })}
              placeholder="SKU or name"
              label="Search products"
            />
            <Select
              aria-label="Status"
              placeholder="Any status"
              allowClear
              value={filters.active === undefined ? undefined : String(filters.active)}
              options={statusOptions}
              onChange={(active?: string) =>
                change({ active: active === undefined ? undefined : active === 'true' })
              }
              style={{ width: 160 }}
            />
          </Flex>
          <Table<ProductSummary>
            rowKey="id"
            loading={products.isFetching}
            dataSource={products.data?.items}
            locale={{ emptyText: 'No products match.' }}
            onChange={(pagination, _filters, sorter, { action }) => {
              if (action === 'sort' && !Array.isArray(sorter)) {
                change({ sort: sortFrom(String(sorter.columnKey), sorter.order) });
              } else if (action === 'paginate') {
                const pageSize = pagination.pageSize ?? filters.pageSize;
                setSearchParams(
                  writeProductFilters({
                    ...filters,
                    page: pageSize === filters.pageSize ? (pagination.current ?? 1) : 1,
                    pageSize,
                  }),
                );
              }
            }}
            columns={[
              {
                key: 'sku',
                title: 'SKU',
                sorter: true,
                sortOrder: sortOrderOf(filters.sort, 'sku'),
                render: (_, product) => (
                  <Link to={`/catalogue/products/${product.id}`}>{product.sku}</Link>
                ),
              },
              {
                key: 'name',
                title: 'Name',
                dataIndex: 'name',
                sorter: true,
                sortOrder: sortOrderOf(filters.sort, 'name'),
              },
              { key: 'category', title: 'Category', dataIndex: 'categoryName' },
              { key: 'units', title: 'Units', dataIndex: 'unitCount', align: 'right' },
              {
                key: 'status',
                title: 'Status',
                render: (_, product) =>
                  product.isActive ? <Tag color="green">Active</Tag> : <Tag>Inactive</Tag>,
              },
            ]}
            pagination={{
              current: products.data?.page ?? filters.page,
              pageSize: products.data?.pageSize ?? filters.pageSize,
              total: products.data?.total ?? 0,
              pageSizeOptions: pageSizes,
              showSizeChanger: true,
              showTotal: (total) => `${total} products`,
            }}
          />
        </Card>
      </Col>
    </Row>
  );
}

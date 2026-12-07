import {
  ArrowDownOutlined,
  ArrowUpOutlined,
  DeleteOutlined,
  EditOutlined,
  PlusOutlined,
} from '@ant-design/icons';
import { useQueryClient } from '@tanstack/react-query';
import { App, Button, Card, Flex, Popconfirm, Skeleton, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { Link } from 'react-router';
import {
  useDeleteCategory,
  useListCategories,
  useUpdateCategory,
} from '../../api/endpoints/catalogue/catalogue';
import type { CategoryTreeNode } from '../../api/model';
import { ForbiddenPage } from '../../app/ErrorPages';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { invalidateCategories } from './catalogueCache';
import { CategoryModal, type CategoryModalTask } from './CategoryModal';

/** A row of the table: a category, where it sits among its siblings, and its subcategories. */
interface CategoryRow {
  key: number;
  id: number;
  name: string;
  slug: string;
  productCount: number;
  topLevel: boolean;
  position: number;
  siblingCount: number;
  children?: CategoryRow[];
}

function toRows(tree: CategoryTreeNode[]): CategoryRow[] {
  return tree.map((top, position) => ({
    key: top.id,
    id: top.id,
    name: top.name,
    slug: top.slug,
    productCount: top.productCount,
    topLevel: true,
    position,
    siblingCount: tree.length,
    children: top.children.map((sub, subPosition) => ({
      key: sub.id,
      id: sub.id,
      name: sub.name,
      slug: sub.slug,
      productCount: sub.productCount,
      topLevel: false,
      position: subPosition,
      siblingCount: top.children.length,
    })),
  }));
}

/** Managing categories is for admins only. */
export function CategoriesPage() {
  const me = useSession();
  return isAdmin(me) ? <Categories /> : <ForbiddenPage />;
}

function Categories() {
  const categories = useListCategories();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const [task, setTask] = useState<CategoryModalTask>();
  const move = useUpdateCategory({
    mutation: { onSuccess: () => void invalidateCategories(queryClient) },
  });
  const remove = useDeleteCategory({
    mutation: {
      onSuccess: () => {
        void invalidateCategories(queryClient);
        notification.success({ title: 'Category deleted.' });
      },
    },
  });

  return (
    <Card>
      <Link to="/catalogue">Back to the catalogue</Link>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3}>Categories</Typography.Title>
        <Button type="primary" icon={<PlusOutlined />} onClick={() => setTask({ kind: 'add' })}>
          New category
        </Button>
      </Flex>
      <Typography.Paragraph type="secondary">
        Products belong to subcategories. Only a category with no subcategories and no products can
        be deleted.
      </Typography.Paragraph>
      {categories.data ? (
        <Table<CategoryRow>
          rowKey="key"
          pagination={false}
          dataSource={toRows(categories.data)}
          expandable={{ defaultExpandAllRows: true }}
          locale={{ emptyText: 'No categories yet.' }}
          columns={[
            { key: 'name', title: 'Name', dataIndex: 'name' },
            { key: 'slug', title: 'Slug', dataIndex: 'slug' },
            { key: 'products', title: 'Products', dataIndex: 'productCount', align: 'right' },
            {
              key: 'actions',
              title: 'Actions',
              render: (_, row) => {
                const empty = row.productCount === 0 && (row.children?.length ?? 0) === 0;
                return (
                  <Space wrap>
                    <Button
                      size="small"
                      icon={<EditOutlined />}
                      aria-label={`Rename ${row.name}`}
                      onClick={() => setTask({ kind: 'rename', category: row })}
                    />
                    <Button
                      size="small"
                      icon={<ArrowUpOutlined />}
                      aria-label={`Move ${row.name} up`}
                      disabled={row.position === 0 || move.isPending}
                      onClick={() =>
                        move.mutate({
                          id: row.id,
                          data: { name: row.name, sortOrder: row.position - 1 },
                        })
                      }
                    />
                    <Button
                      size="small"
                      icon={<ArrowDownOutlined />}
                      aria-label={`Move ${row.name} down`}
                      disabled={row.position === row.siblingCount - 1 || move.isPending}
                      onClick={() =>
                        move.mutate({
                          id: row.id,
                          data: { name: row.name, sortOrder: row.position + 1 },
                        })
                      }
                    />
                    {row.topLevel && (
                      <Button
                        size="small"
                        icon={<PlusOutlined />}
                        aria-label={`Add a subcategory to ${row.name}`}
                        onClick={() => setTask({ kind: 'add', parent: row })}
                      >
                        Subcategory
                      </Button>
                    )}
                    <Popconfirm
                      title={`Delete ${row.name}?`}
                      okText="Delete"
                      okButtonProps={{ danger: true }}
                      onConfirm={() => remove.mutate({ id: row.id })}
                    >
                      <Button
                        size="small"
                        danger
                        icon={<DeleteOutlined />}
                        aria-label={`Delete ${row.name}`}
                        disabled={!empty}
                      />
                    </Popconfirm>
                  </Space>
                );
              },
            },
          ]}
        />
      ) : (
        <Skeleton active />
      )}
      {task && <CategoryModal task={task} onClose={() => setTask(undefined)} />}
    </Card>
  );
}

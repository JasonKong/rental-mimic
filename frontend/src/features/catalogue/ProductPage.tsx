import { useQueryClient } from '@tanstack/react-query';
import { App, Card, Descriptions, Flex, Form, Skeleton, Table, Tabs, Tag, Typography } from 'antd';
import { Link, useParams, useSearchParams } from 'react-router';
import {
  getGetProductQueryKey,
  useGetProduct,
  useGetProductStock,
  useListCategories,
  useUpdateProduct,
} from '../../api/endpoints/catalogue/catalogue';
import type { BranchStock, ProductResponse } from '../../api/model';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { formatMinutes } from '../../app/format';
import { slugOrNull } from '../../app/formRules';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateProducts } from './catalogueCache';
import { ProductForm, type ProductFormValues } from './ProductForm';
import { ProductImagesTab } from './ProductImagesTab';

const tabs = ['details', 'images', 'stock'];

/** One product: its details and specifications, its pictures, and its assets by branch. */
export function ProductPage() {
  const { id } = useParams();
  if (id === undefined || !/^[1-9][0-9]{0,8}$/.test(id)) {
    return <NotFoundPage />;
  }

  return <Product key={id} id={Number(id)} />;
}

function Product({ id }: { id: number }) {
  const product = useGetProduct(id, { query: { meta: { handlesErrors: true } } });
  const [searchParams, setSearchParams] = useSearchParams();
  const asked = searchParams.get('tab');
  const tab = asked !== null && tabs.includes(asked) ? asked : 'details';

  if (product.isPending) {
    return <Skeleton active />;
  }

  if (product.isError) {
    return <ErrorResult error={product.error} />;
  }

  const data = product.data;
  return (
    <Card>
      <Link to="/catalogue">Back to the catalogue</Link>
      <Flex align="center" gap="small">
        <Typography.Title level={3}>
          {data.sku} {data.name}
        </Typography.Title>
        {!data.isActive && <Tag>Inactive</Tag>}
      </Flex>
      <Typography.Paragraph type="secondary">
        {data.parentCategoryName} › {data.categoryName}
      </Typography.Paragraph>
      <Tabs
        activeKey={tab}
        onChange={(key) =>
          setSearchParams(key === 'details' ? {} : { tab: key }, { replace: true })
        }
        items={[
          { key: 'details', label: 'Details', children: <ProductDetails product={data} /> },
          {
            key: 'images',
            label: `Pictures (${data.images.length})`,
            children: <ProductImagesTab product={data} />,
          },
          { key: 'stock', label: 'Stock', children: <StockTab product={data} /> },
        ]}
      />
    </Card>
  );
}

/** Admins edit the product; everyone else reads it. */
function ProductDetails({ product }: { product: ProductResponse }) {
  const me = useSession();
  if (isAdmin(me)) {
    // A new version (saved here, or reloaded after a conflict) starts the form afresh.
    return <EditProduct key={product.version} product={product} />;
  }

  return (
    <>
      <Descriptions
        column={1}
        items={[
          { key: 'sku', label: 'SKU', children: product.sku },
          { key: 'name', label: 'Name', children: product.name },
          {
            key: 'category',
            label: 'Category',
            children: `${product.parentCategoryName} › ${product.categoryName}`,
          },
          { key: 'description', label: 'Description', children: product.description || '—' },
          {
            key: 'turnaround',
            label: 'Turnaround',
            children: formatMinutes(product.turnaroundMinutes),
          },
          {
            key: 'service',
            label: 'Service',
            children:
              product.serviceIntervalDays === null || product.serviceIntervalDays === undefined
                ? 'No schedule'
                : `Every ${product.serviceIntervalDays} days, about ${formatMinutes(product.serviceMinutes)}`,
          },
          { key: 'status', label: 'Status', children: product.isActive ? 'Active' : 'Inactive' },
        ]}
      />
      <Typography.Title level={5}>Specifications</Typography.Title>
      <Table
        rowKey="name"
        size="small"
        pagination={false}
        dataSource={[...product.specs]}
        locale={{ emptyText: 'No specifications.' }}
        columns={[
          { key: 'name', title: 'Name', dataIndex: 'name' },
          { key: 'value', title: 'Value', dataIndex: 'value' },
        ]}
      />
    </>
  );
}

function EditProduct({ product }: { product: ProductResponse }) {
  const [form] = Form.useForm<ProductFormValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const categories = useListCategories();
  const update = useUpdateProduct({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void invalidateProducts(queryClient);
        queryClient.setQueryData(getGetProductQueryKey(saved.id), saved);
        notification.success({ title: `Product ${saved.sku} saved.` });
      },
      onError: (error) => {
        if (error.code !== 'STALE_VERSION') {
          handleFormError(error);
          return;
        }

        notification.warning({
          title: 'Someone else changed this product.',
          description: 'The form now shows their version. Make your change again and save.',
        });
        void queryClient.invalidateQueries({ queryKey: getGetProductQueryKey(product.id) });
      },
    },
  });

  return (
    <ProductForm
      form={form}
      mode="edit"
      initialValues={{ ...product, specs: [...product.specs] }}
      categories={categories.data}
      saving={update.isPending}
      onFinish={({
        sku,
        name,
        slug,
        description,
        categoryId,
        turnaroundMinutes,
        serviceIntervalDays,
        serviceMinutes,
        specs,
        isActive,
      }) =>
        update.mutate({
          id: product.id,
          data: {
            sku,
            name,
            slug: slugOrNull(slug),
            description,
            categoryId,
            turnaroundMinutes,
            serviceIntervalDays,
            serviceMinutes,
            specs,
            isActive,
          },
          headers: { 'If-Match': `"${product.version}"` },
        })
      }
    />
  );
}

/** The product's assets at each branch, by status. */
function StockTab({ product }: { product: ProductResponse }) {
  const stock = useGetProductStock(product.id);
  const rows = stock.data ?? [];
  const total = (pick: (row: BranchStock) => number) =>
    rows.reduce((sum, row) => sum + pick(row), 0);

  return (
    <Table<BranchStock>
      rowKey="branchId"
      size="small"
      loading={stock.isPending}
      pagination={false}
      dataSource={rows}
      locale={{ emptyText: 'No branch has this product yet.' }}
      columns={[
        {
          key: 'branch',
          title: 'Branch',
          render: (_, row) => (
            <Link to={`/assets?productId=${product.id}&branchId=${row.branchId}`}>
              {row.branchCode} {row.branchName}
            </Link>
          ),
        },
        { key: 'inService', title: 'In service', dataIndex: 'inService', align: 'right' },
        { key: 'underRepair', title: 'Under repair', dataIndex: 'underRepair', align: 'right' },
        { key: 'retired', title: 'Retired', dataIndex: 'retired', align: 'right' },
      ]}
      summary={() =>
        rows.length > 1 && (
          <Table.Summary.Row>
            <Table.Summary.Cell index={0}>All branches</Table.Summary.Cell>
            <Table.Summary.Cell index={1} align="right">
              {total((row) => row.inService)}
            </Table.Summary.Cell>
            <Table.Summary.Cell index={2} align="right">
              {total((row) => row.underRepair)}
            </Table.Summary.Cell>
            <Table.Summary.Cell index={3} align="right">
              {total((row) => row.retired)}
            </Table.Summary.Cell>
          </Table.Summary.Row>
        )
      }
    />
  );
}

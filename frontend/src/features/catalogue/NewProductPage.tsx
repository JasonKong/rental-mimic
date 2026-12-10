import { useQueryClient } from '@tanstack/react-query';
import { App, Card, Form, Typography } from 'antd';
import { Link, useNavigate } from 'react-router';
import {
  getGetProductQueryKey,
  useCreateProduct,
  useListCategories,
} from '../../api/endpoints/catalogue/catalogue';
import { ForbiddenPage } from '../../app/ErrorPages';
import { slugOrNull } from '../../app/formRules';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateProducts } from './catalogueCache';
import { ProductForm, type ProductFormValues } from './ProductForm';

/** Creating a product is for admins only. */
export function NewProductPage() {
  const me = useSession();
  return isAdmin(me) ? <NewProduct /> : <ForbiddenPage />;
}

function NewProduct() {
  const [form] = Form.useForm<ProductFormValues>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const categories = useListCategories();
  const create = useCreateProduct({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error: unknown) => handleFormError(error),
      onSuccess: (product) => {
        void invalidateProducts(queryClient);
        queryClient.setQueryData(getGetProductQueryKey(product.id), product);
        notification.success({ title: `Product ${product.sku} created.` });
        void navigate(`/catalogue/products/${product.id}`);
      },
    },
  });

  return (
    <Card>
      <Link to="/catalogue">Back to the catalogue</Link>
      <Typography.Title level={3}>New product</Typography.Title>
      <ProductForm
        form={form}
        mode="create"
        categories={categories.data}
        saving={create.isPending}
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
        }) =>
          create.mutate({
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
            },
          })
        }
      />
    </Card>
  );
}

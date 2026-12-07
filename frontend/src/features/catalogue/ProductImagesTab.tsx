import {
  ArrowDownOutlined,
  ArrowUpOutlined,
  DeleteOutlined,
  UploadOutlined,
} from '@ant-design/icons';
import { useMutation, useQueryClient, type QueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Form,
  Input,
  Modal,
  Popconfirm,
  Space,
  Table,
  Tag,
  Typography,
  Upload,
  type FormRule,
  type UploadFile,
} from 'antd';
import { useState } from 'react';
import {
  getGetProductQueryKey,
  uploadProductImage,
  useDeleteProductImage,
  useOrderProductImages,
  useUpdateProductImage,
} from '../../api/endpoints/catalogue/catalogue';
import type { ProductImageResponse, ProductResponse } from '../../api/model';
import { requiredText } from '../../app/formRules';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { imageLimits } from './productRules';

const describeIt = 'Say what the picture shows, for people who cannot see it.';
const altTextRules = requiredText(describeIt, imageLimits.altText);

const imageRules: FormRule[] = [
  {
    validator: (_, files: UploadFile[] | undefined) => {
      const file = files?.[0]?.originFileObj;
      if (file === undefined) {
        return Promise.reject(new Error('Choose a picture.'));
      }

      if (!imageLimits.types.includes(file.type)) {
        return Promise.reject(new Error('Send a PNG, JPEG or WebP image.'));
      }

      if (file.size > imageLimits.bytes) {
        return Promise.reject(new Error('Use a picture of at most 2 MB.'));
      }

      return Promise.resolve();
    },
  },
];

function refreshProduct(queryClient: QueryClient, productId: number): Promise<void> {
  return queryClient.invalidateQueries({ queryKey: getGetProductQueryKey(productId) });
}

/**
 * A product's pictures, in their order; the first is its main picture on the storefront.
 * Admins upload, describe, order and delete them; everyone else looks.
 */
export function ProductImagesTab({ product }: { product: ProductResponse }) {
  const me = useSession();
  const admin = isAdmin(me);
  const images = product.images;
  const [describing, setDescribing] = useState<ProductImageResponse | null>(null);

  return (
    <>
      {admin &&
        (images.length < imageLimits.perProduct ? (
          <AddImage product={product} />
        ) : (
          <Typography.Paragraph type="secondary">
            A product has at most {imageLimits.perProduct} pictures. Delete one to add another.
          </Typography.Paragraph>
        ))}
      <Table<ProductImageResponse>
        rowKey="id"
        pagination={false}
        dataSource={[...images]}
        locale={{ emptyText: 'No pictures yet.' }}
        columns={[
          {
            key: 'picture',
            title: 'Picture',
            width: 160,
            render: (_, image) => (
              <img
                src={image.url}
                alt={image.altText}
                width={144}
                style={{ height: 'auto', display: 'block' }}
              />
            ),
          },
          {
            key: 'altText',
            title: 'Description',
            render: (_, image, index) => (
              <Space orientation="vertical" size={4}>
                {index === 0 && <Tag color="blue">Main picture</Tag>}
                <span>{image.altText}</span>
              </Space>
            ),
          },
          {
            key: 'size',
            title: 'Size',
            width: 160,
            render: (_, image) => (
              <>
                {image.width} × {image.height}
                <br />
                <Typography.Text type="secondary">
                  {formatKilobytes(image.byteSize)}
                </Typography.Text>
              </>
            ),
          },
          ...(admin
            ? [
                {
                  key: 'actions',
                  title: '',
                  width: 240,
                  render: (_: unknown, image: ProductImageResponse, index: number) => (
                    <ImageActions
                      product={product}
                      image={image}
                      index={index}
                      onDescribe={() => setDescribing(image)}
                    />
                  ),
                },
              ]
            : []),
        ]}
      />
      {describing !== null && (
        <DescribeImage product={product} image={describing} onClose={() => setDescribing(null)} />
      )}
    </>
  );
}

interface AddImageValues {
  image: UploadFile[];
  alt: string;
}

function AddImage({ product }: { product: ProductResponse }) {
  const [form] = Form.useForm<AddImageValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const upload = useMutation({
    meta: { handlesErrors: true },
    // The body is the file itself, sent with its own type; the generated client assumes PNG.
    mutationFn: ({ file, alt }: { file: File; alt: string }) =>
      uploadProductImage(product.id, file, { alt }, { headers: { 'Content-Type': file.type } }),
    onSuccess: () => {
      void refreshProduct(queryClient, product.id);
      form.resetFields();
      notification.success({ title: 'Picture added.' });
    },
    onError: (error) => handleFormError(error),
  });

  return (
    <Form
      form={form}
      layout="inline"
      style={{ marginBottom: 16, rowGap: 8 }}
      onFinish={({ image, alt }) => {
        const file = image[0]?.originFileObj;
        if (file !== undefined) {
          upload.mutate({ file, alt: alt.trim() });
        }
      }}
    >
      <Form.Item
        label="Picture"
        required
        name="image"
        valuePropName="fileList"
        getValueFromEvent={(event: { fileList: UploadFile[] }) => event.fileList}
        rules={imageRules}
        extra="PNG, JPEG or WebP, at most 2 MB."
      >
        <Upload accept={imageLimits.types.join(',')} maxCount={1} beforeUpload={() => false}>
          <Button icon={<UploadOutlined />}>Choose a file</Button>
        </Upload>
      </Form.Item>
      <Form.Item label="Description" name="alt" rules={altTextRules}>
        <Input style={{ width: 320 }} />
      </Form.Item>
      <Form.Item>
        <Button type="primary" htmlType="submit" loading={upload.isPending}>
          Add picture
        </Button>
      </Form.Item>
    </Form>
  );
}

function ImageActions({
  product,
  image,
  index,
  onDescribe,
}: {
  product: ProductResponse;
  image: ProductImageResponse;
  index: number;
  onDescribe: () => void;
}) {
  const queryClient = useQueryClient();
  const order = useOrderProductImages({
    mutation: { onSuccess: () => refreshProduct(queryClient, product.id) },
  });
  const remove = useDeleteProductImage({
    mutation: { onSuccess: () => refreshProduct(queryClient, product.id) },
  });
  const ids = product.images.map((each) => each.id);
  const move = (by: -1 | 1) => {
    const imageIds = [...ids];
    const other = index + by;
    [imageIds[index], imageIds[other]] = [imageIds[other] as number, imageIds[index] as number];
    order.mutate({ id: product.id, data: { imageIds } });
  };
  const which = `picture ${index + 1}`;

  return (
    <Space wrap>
      <Button onClick={onDescribe} aria-label={`Change the description of ${which}`}>
        Describe
      </Button>
      <Button
        icon={<ArrowUpOutlined />}
        disabled={index === 0}
        loading={order.isPending}
        onClick={() => move(-1)}
        aria-label={`Move ${which} up`}
      />
      <Button
        icon={<ArrowDownOutlined />}
        disabled={index === ids.length - 1}
        loading={order.isPending}
        onClick={() => move(1)}
        aria-label={`Move ${which} down`}
      />
      <Popconfirm
        title={`Delete ${which}?`}
        description="It leaves the storefront too."
        okText="Delete"
        okButtonProps={{ danger: true }}
        cancelText="Keep"
        onConfirm={() => remove.mutate({ id: product.id, imageId: image.id })}
      >
        <Button
          danger
          icon={<DeleteOutlined />}
          loading={remove.isPending}
          aria-label={`Delete ${which}`}
        />
      </Popconfirm>
    </Space>
  );
}

function DescribeImage({
  product,
  image,
  onClose,
}: {
  product: ProductResponse;
  image: ProductImageResponse;
  onClose: () => void;
}) {
  const [form] = Form.useForm<{ altText: string }>();
  const queryClient = useQueryClient();
  const handleFormError = useFormErrorHandler(form);
  const update = useUpdateProductImage({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: () => {
        void refreshProduct(queryClient, product.id);
        onClose();
      },
      onError: (error) => handleFormError(error),
    },
  });

  return (
    <Modal
      open
      title="Describe the picture"
      okText="Save"
      onOk={() => form.submit()}
      confirmLoading={update.isPending}
      onCancel={onClose}
      destroyOnHidden
    >
      <Form
        form={form}
        layout="vertical"
        initialValues={{ altText: image.altText }}
        onFinish={({ altText }) =>
          update.mutate({ id: product.id, imageId: image.id, data: { altText: altText.trim() } })
        }
      >
        <Form.Item label="Description" name="altText" rules={altTextRules} extra={describeIt}>
          <Input.TextArea autoSize={{ minRows: 2, maxRows: 4 }} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

function formatKilobytes(bytes: number): string {
  return `${Math.max(1, Math.round(bytes / 1024)).toLocaleString('en-NZ')} KB`;
}

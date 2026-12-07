import { useQueryClient } from '@tanstack/react-query';
import { App, Form, Input, Modal } from 'antd';
import { useCreateCategory, useUpdateCategory } from '../../api/endpoints/catalogue/catalogue';
import type { CategoryResponse } from '../../api/model';
import { slugOrNull, slugRules } from '../../app/formRules';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateCategories } from './catalogueCache';
import { categoryRules } from './categoryRules';

/** What the modal does: add a category (top-level, or under `parent`), or rename one. */
export type CategoryModalTask =
  | { kind: 'add'; parent?: { id: number; name: string } }
  | { kind: 'rename'; category: { id: number; name: string; slug: string; position: number } };

/** Adds or renames a category, and sets its slug. Renaming keeps the category where it is. */
export function CategoryModal({ task, onClose }: { task: CategoryModalTask; onClose: () => void }) {
  const [form] = Form.useForm<{ name: string; slug: string }>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const mutation = {
    meta: { handlesErrors: true },
    onError: (error: unknown) => handleFormError(error),
    onSuccess: (saved: CategoryResponse) => {
      void invalidateCategories(queryClient);
      notification.success({ title: `Category ${saved.name} saved.` });
      onClose();
    },
  };
  const create = useCreateCategory({ mutation });
  const update = useUpdateCategory({ mutation });

  const title =
    task.kind === 'rename'
      ? `Rename ${task.category.name}`
      : task.parent
        ? `New subcategory of ${task.parent.name}`
        : 'New category';

  return (
    <Modal
      open
      title={title}
      okText="Save"
      confirmLoading={create.isPending || update.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Form
        form={form}
        layout="vertical"
        initialValues={
          task.kind === 'rename'
            ? { name: task.category.name, slug: task.category.slug }
            : { name: '', slug: '' }
        }
        onFinish={({ name, slug }) => {
          if (task.kind === 'rename') {
            update.mutate({
              id: task.category.id,
              data: { name, sortOrder: task.category.position, slug: slugOrNull(slug) },
            });
          } else {
            create.mutate({
              data: { name, parentId: task.parent?.id ?? null, slug: slugOrNull(slug) },
            });
          }
        }}
      >
        <Form.Item label="Name" name="name" rules={categoryRules.name}>
          <Input autoFocus />
        </Form.Item>
        <Form.Item
          label="Slug"
          name="slug"
          rules={slugRules}
          extra={
            task.kind === 'rename'
              ? "The category's name in storefront addresses."
              : "The category's name in storefront addresses. Leave it empty to make one from the name."
          }
        >
          <Input />
        </Form.Item>
      </Form>
    </Modal>
  );
}

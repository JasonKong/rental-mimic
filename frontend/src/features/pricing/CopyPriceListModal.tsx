import { useQueryClient } from '@tanstack/react-query';
import { App, Form, Input, Modal } from 'antd';
import { useNavigate } from 'react-router';
import { getGetPriceListQueryKey, useCopyPriceList } from '../../api/endpoints/pricing/pricing';
import { formatCalendarDate } from '../../app/format';
import { requiredText } from '../../app/formRules';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidatePriceLists } from './pricingCache';

interface CopyValues {
  name: string;
  validFrom: string;
}

/** The list a new version is copied from. */
export interface CopySource {
  id: number;
  name: string;
  validFrom: string;
}

/**
 * Starts a new version of a price list: the same region, currency and rates, from a later date.
 * The old version stays, so what was priced from it can still be explained.
 */
export function CopyPriceListModal({
  source,
  onClose,
}: {
  source: CopySource;
  onClose: () => void;
}) {
  const [form] = Form.useForm<CopyValues>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const starts = formatCalendarDate(source.validFrom);
  const copy = useCopyPriceList({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error: unknown) => handleFormError(error),
      onSuccess: (created) => {
        void invalidatePriceLists(queryClient);
        queryClient.setQueryData(getGetPriceListQueryKey(created.id), created);
        notification.success({ title: `Price list ${created.name} created.` });
        onClose();
        void navigate(`/price-lists/${created.id}`);
      },
    },
  });

  return (
    <Modal
      open
      title={`New version of ${source.name}`}
      okText="Create version"
      confirmLoading={copy.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
    >
      <Form
        form={form}
        name="copyPriceList"
        layout="vertical"
        onFinish={({ name, validFrom }) =>
          copy.mutate({ id: source.id, data: { name, validFrom } })
        }
      >
        <Form.Item label="Name" name="name" rules={requiredText('Enter a name.', 100)}>
          <Input placeholder="Such as North from July 2027" />
        </Form.Item>
        <Form.Item
          label="Valid from"
          name="validFrom"
          extra={`It starts with the rates of ${source.name}, which starts on ${starts}.`}
          rules={[
            { required: true, message: 'Choose a date.' },
            {
              // ISO dates compare as text.
              validator: (_, value?: string) =>
                value === undefined || value === '' || value > source.validFrom
                  ? Promise.resolve()
                  : Promise.reject(
                      new Error(`Use a date after ${starts}, when the list it copies starts.`),
                    ),
            },
          ]}
        >
          <Input type="date" />
        </Form.Item>
      </Form>
    </Modal>
  );
}

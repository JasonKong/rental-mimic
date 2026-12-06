import { DeleteOutlined } from '@ant-design/icons';
import { useQueryClient } from '@tanstack/react-query';
import { App, Button, Checkbox, Form, Input, Popconfirm, Table } from 'antd';
import {
  useAddClosure,
  useDeleteClosure,
  useListClosures,
} from '../../api/endpoints/branches/branches';
import { useAddRegionClosure } from '../../api/endpoints/regions/regions';
import type { BranchResponse, ClosureResponse } from '../../api/model';
import { ErrorResult } from '../../app/ErrorPages';
import { canManageBranch, canManageRegion } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateClosures } from './branchCache';

interface ClosureFormValues {
  date: string;
  reason: string;
  wholeRegion?: boolean;
}

/** The days a branch is closed. Those who manage the branch add and remove them. */
export function ClosuresTab({ branch }: { branch: BranchResponse }) {
  const me = useSession();
  const manages = canManageBranch(me, branch);
  const closures = useListClosures(branch.id, undefined, {
    query: { meta: { handlesErrors: true } },
  });

  if (closures.isError) {
    return <ErrorResult error={closures.error} />;
  }

  return (
    <>
      {manages && (
        <AddClosure branch={branch} wholeRegionAllowed={canManageRegion(me, branch.regionId)} />
      )}
      <Table<ClosureResponse>
        rowKey="id"
        loading={closures.isPending}
        dataSource={closures.data}
        pagination={false}
        locale={{ emptyText: 'No closures.' }}
        style={{ maxWidth: 720 }}
        columns={[
          { key: 'date', title: 'Date', dataIndex: 'date', width: 140 },
          { key: 'reason', title: 'Reason', dataIndex: 'reason' },
          ...(manages
            ? [
                {
                  key: 'actions',
                  title: '',
                  width: 120,
                  render: (_: unknown, closure: ClosureResponse) => (
                    <RemoveClosure closure={closure} />
                  ),
                },
              ]
            : []),
        ]}
      />
    </>
  );
}

function AddClosure({
  branch,
  wholeRegionAllowed,
}: {
  branch: BranchResponse;
  wholeRegionAllowed: boolean;
}) {
  const [form] = Form.useForm<ClosureFormValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const mutation = {
    meta: { handlesErrors: true },
    onError: (error: unknown) => handleFormError(error),
  };
  const add = useAddClosure({
    mutation: {
      ...mutation,
      onSuccess: (closure) => {
        void invalidateClosures(queryClient, branch.id);
        form.resetFields();
        notification.success({ title: `${branch.code} is closed on ${closure.date}.` });
      },
    },
  });
  const addToRegion = useAddRegionClosure({
    mutation: {
      ...mutation,
      onSuccess: ({ added, skippedBranchIds }) => {
        for (const branchId of new Set(added.map((closure) => closure.branchId))) {
          void invalidateClosures(queryClient, branchId);
        }

        form.resetFields();
        notification.success({
          title: `Closure added to ${count(added.length, 'branch', 'branches')} in ${branch.regionName}.`,
          description:
            skippedBranchIds.length > 0
              ? `${count(skippedBranchIds.length, 'branch', 'branches')} already had a closure that day and kept it.`
              : undefined,
        });
      },
    },
  });

  return (
    <Form
      form={form}
      layout="inline"
      style={{ marginBottom: 16, rowGap: 8 }}
      onFinish={({ date, reason, wholeRegion }) => {
        const data = { date, reason };
        if (wholeRegion) {
          addToRegion.mutate({ id: branch.regionId, data });
        } else {
          add.mutate({ id: branch.id, data });
        }
      }}
    >
      <Form.Item label="Date" name="date" rules={[{ required: true, message: 'Choose a date.' }]}>
        <Input type="date" />
      </Form.Item>
      <Form.Item
        label="Reason"
        name="reason"
        rules={[
          { required: true, whitespace: true, message: 'Enter a reason.' },
          { max: 200, message: 'Use at most 200 characters.' },
        ]}
      >
        <Input style={{ width: 240 }} />
      </Form.Item>
      {wholeRegionAllowed && (
        <Form.Item name="wholeRegion" valuePropName="checked">
          <Checkbox>Every branch in {branch.regionName}</Checkbox>
        </Form.Item>
      )}
      <Form.Item>
        <Button type="primary" htmlType="submit" loading={add.isPending || addToRegion.isPending}>
          Add closure
        </Button>
      </Form.Item>
    </Form>
  );
}

function RemoveClosure({ closure }: { closure: ClosureResponse }) {
  const queryClient = useQueryClient();
  const remove = useDeleteClosure({
    mutation: { onSuccess: () => invalidateClosures(queryClient, closure.branchId) },
  });

  return (
    <Popconfirm
      title={`Remove the closure on ${closure.date}?`}
      okText="Remove"
      cancelText="Keep"
      onConfirm={() => remove.mutate({ id: closure.branchId, closureId: closure.id })}
    >
      <Button
        icon={<DeleteOutlined />}
        loading={remove.isPending}
        aria-label={`Remove the closure on ${closure.date}`}
      >
        Remove
      </Button>
    </Popconfirm>
  );
}

function count(n: number, one: string, many: string): string {
  return `${n} ${n === 1 ? one : many}`;
}

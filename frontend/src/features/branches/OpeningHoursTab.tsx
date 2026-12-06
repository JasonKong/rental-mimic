import { useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Checkbox,
  Flex,
  Form,
  Input,
  Skeleton,
  Table,
  Typography,
  type FormInstance,
  type FormRule,
} from 'antd';
import { useMemo } from 'react';
import {
  getGetBranchCalendarQueryKey,
  getGetOpeningHoursQueryKey,
  useGetOpeningHours,
  useReplaceOpeningHours,
} from '../../api/endpoints/branches/branches';
import type { BranchResponse, DayOfWeek, WeekHours } from '../../api/model';
import { ErrorResult } from '../../app/ErrorPages';
import { canManageBranch } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { toRowField, toRows, toWeek, weekDays, type DayRow } from './openingHours';

type HoursFormValues = { days: Omit<DayRow, 'dayOfWeek'>[] };

/** The week's hours: a grid to edit for those who manage the branch, a table for the rest. */
export function OpeningHoursTab({ branch }: { branch: BranchResponse }) {
  const me = useSession();
  const hours = useGetOpeningHours(branch.id, { query: { meta: { handlesErrors: true } } });

  if (hours.isPending) {
    return <Skeleton active />;
  }

  if (hours.isError) {
    return <ErrorResult error={hours.error} />;
  }

  return (
    <>
      <Typography.Paragraph type="secondary">
        Local time in {branch.timeZoneId}. A day that is not open is closed all day.
      </Typography.Paragraph>
      {canManageBranch(me, branch) ? (
        // Saved or reloaded hours start the grid afresh.
        <HoursGrid key={hours.dataUpdatedAt} branchId={branch.id} week={hours.data} />
      ) : (
        <HoursTable week={hours.data} />
      )}
    </>
  );
}

function HoursTable({ week }: { week: WeekHours }) {
  const rows = toRows(week);
  return (
    <Table
      rowKey="dayOfWeek"
      dataSource={rows}
      pagination={false}
      size="small"
      style={{ maxWidth: 480 }}
      columns={[
        { key: 'day', title: 'Day', dataIndex: 'dayOfWeek' },
        {
          key: 'hours',
          title: 'Hours',
          render: (_, row: DayRow) => (row.open ? `${row.opensAt} to ${row.closesAt}` : 'Closed'),
        },
      ]}
    />
  );
}

function HoursGrid({ branchId, week }: { branchId: number; week: WeekHours }) {
  const [form] = Form.useForm<HoursFormValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const initialValues = useMemo(() => ({ days: toRows(week) }), [week]);
  const replace = useReplaceOpeningHours({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void queryClient.invalidateQueries({ queryKey: getGetBranchCalendarQueryKey(branchId) });
        queryClient.setQueryData(getGetOpeningHoursQueryKey(branchId), saved);
        notification.success({ title: 'Opening hours saved.' });
      },
    },
  });

  return (
    <Form
      form={form}
      initialValues={initialValues}
      onFinish={(values) => {
        const rows = weekDays.map((dayOfWeek, index) => ({ dayOfWeek, ...values.days[index]! }));
        const { week: data, rowOf } = toWeek(rows);
        replace.mutate(
          { id: branchId, data },
          { onError: (error) => handleFormError(error, { mapField: toRowField(rowOf) }) },
        );
      }}
    >
      {weekDays.map((day, index) => (
        <HoursRow key={day} form={form} day={day} index={index} />
      ))}
      <Button type="primary" htmlType="submit" loading={replace.isPending}>
        Save hours
      </Button>
    </Form>
  );
}

function HoursRow({
  form,
  day,
  index,
}: {
  form: FormInstance<HoursFormValues>;
  day: DayOfWeek;
  index: number;
}) {
  const open = Form.useWatch(['days', index, 'open'], form) as boolean | undefined;
  const field = (name: keyof Omit<DayRow, 'dayOfWeek'>) => ['days', index, name];

  return (
    <Flex gap="middle" align="start" wrap>
      <Form.Item name={field('open')} valuePropName="checked" style={{ width: 140 }}>
        <Checkbox>{day}</Checkbox>
      </Form.Item>
      <Form.Item
        name={field('opensAt')}
        dependencies={[field('open')]}
        rules={[timeRule(index, 'Enter the opening time.')]}
      >
        <Input type="time" aria-label={`${day} opens at`} disabled={!open} />
      </Form.Item>
      <Form.Item
        name={field('closesAt')}
        dependencies={[field('open'), field('opensAt')]}
        rules={[
          timeRule(index, 'Enter the closing time.'),
          ({ getFieldValue }) => ({
            validator: (_, closesAt?: string) => {
              const opensAt = getFieldValue(['days', index, 'opensAt']) as string | undefined;
              return !getFieldValue(['days', index, 'open']) ||
                !opensAt ||
                !closesAt ||
                closesAt > opensAt
                ? Promise.resolve()
                : Promise.reject(new Error('Closing time must be after opening time.'));
            },
          }),
        ]}
      >
        <Input type="time" aria-label={`${day} closes at`} disabled={!open} />
      </Form.Item>
    </Flex>
  );
}

/** A time is needed only on a day the branch opens. */
function timeRule(index: number, message: string): FormRule {
  return ({ getFieldValue }) => ({
    validator: (_, value?: string) =>
      getFieldValue(['days', index, 'open']) && !value
        ? Promise.reject(new Error(message))
        : Promise.resolve(),
  });
}

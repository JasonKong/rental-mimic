import { useQueryClient } from '@tanstack/react-query';
import { App, Card, Form, Typography } from 'antd';
import { Link, useNavigate } from 'react-router';
import { getGetBranchQueryKey, useCreateBranch } from '../../api/endpoints/branches/branches';
import { useListRegions } from '../../api/endpoints/regions/regions';
import { ForbiddenPage } from '../../app/ErrorPages';
import { slugOrNull } from '../../app/formRules';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateBranchLists } from './branchCache';
import { BranchDetailsForm, type BranchFormValues } from './BranchDetailsForm';

/** Creating a branch is for admins only. */
export function NewBranchPage() {
  const me = useSession();
  return isAdmin(me) ? <NewBranch /> : <ForbiddenPage />;
}

function NewBranch() {
  const [form] = Form.useForm<BranchFormValues>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const regions = useListRegions();
  const create = useCreateBranch({
    mutation: {
      meta: { handlesErrors: true },
      onError: (error: unknown) => handleFormError(error),
      onSuccess: (branch) => {
        void invalidateBranchLists(queryClient);
        queryClient.setQueryData(getGetBranchQueryKey(branch.id), branch);
        notification.success({ title: `Branch ${branch.code} created.` });
        void navigate(`/branches/${branch.id}`);
      },
    },
  });

  return (
    <Card>
      <Link to="/branches">All branches</Link>
      <Typography.Title level={3}>New branch</Typography.Title>
      <BranchDetailsForm
        form={form}
        mode="create"
        regions={regions.data}
        saving={create.isPending}
        onFinish={({
          code,
          name,
          slug,
          regionId,
          timeZoneId,
          addressLine,
          city,
          postcode,
          phone,
        }) =>
          create.mutate({
            data: {
              code,
              name,
              slug: slugOrNull(slug),
              regionId,
              timeZoneId,
              addressLine,
              city,
              postcode,
              phone,
            },
          })
        }
      />
    </Card>
  );
}

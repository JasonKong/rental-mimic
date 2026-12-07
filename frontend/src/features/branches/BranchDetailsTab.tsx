import { useQueryClient } from '@tanstack/react-query';
import { App, Descriptions, Form } from 'antd';
import { getGetBranchQueryKey, useUpdateBranch } from '../../api/endpoints/branches/branches';
import { useListRegions } from '../../api/endpoints/regions/regions';
import type { BranchResponse } from '../../api/model';
import { slugOrNull } from '../../app/formRules';
import { isAdmin } from '../../app/permissions';
import { useSession } from '../../app/session';
import { useFormErrorHandler } from '../../app/useFormErrorHandler';
import { invalidateBranchLists } from './branchCache';
import { BranchDetailsForm, type BranchFormValues } from './BranchDetailsForm';

/** Admins edit a branch's details; everyone else reads them. */
export function BranchDetailsTab({ branch }: { branch: BranchResponse }) {
  const me = useSession();
  if (isAdmin(me)) {
    // A new version (saved here, or reloaded after a conflict) starts the form afresh.
    return <EditBranch key={branch.version} branch={branch} />;
  }

  return (
    <Descriptions
      column={1}
      items={[
        { key: 'code', label: 'Code', children: branch.code },
        { key: 'name', label: 'Name', children: branch.name },
        { key: 'region', label: 'Region', children: branch.regionName },
        { key: 'zone', label: 'Time zone', children: branch.timeZoneId },
        { key: 'address', label: 'Street address', children: branch.addressLine },
        { key: 'city', label: 'City', children: branch.city },
        { key: 'postcode', label: 'Postcode', children: branch.postcode },
        { key: 'phone', label: 'Phone', children: branch.phone },
        { key: 'status', label: 'Status', children: branch.isActive ? 'Active' : 'Inactive' },
      ]}
    />
  );
}

function EditBranch({ branch }: { branch: BranchResponse }) {
  const [form] = Form.useForm<BranchFormValues>();
  const queryClient = useQueryClient();
  const { notification } = App.useApp();
  const handleFormError = useFormErrorHandler(form);
  const regions = useListRegions();
  const update = useUpdateBranch({
    mutation: {
      meta: { handlesErrors: true },
      onSuccess: (saved) => {
        void invalidateBranchLists(queryClient);
        queryClient.setQueryData(getGetBranchQueryKey(saved.id), saved);
        notification.success({ title: `Branch ${saved.code} saved.` });
      },
      onError: (error) => {
        if (error.code !== 'STALE_VERSION') {
          handleFormError(error);
          return;
        }

        notification.warning({
          title: 'Someone else changed this branch.',
          description: 'The form now shows their version. Make your change again and save.',
        });
        void queryClient.invalidateQueries({ queryKey: getGetBranchQueryKey(branch.id) });
      },
    },
  });

  return (
    <BranchDetailsForm
      form={form}
      mode="edit"
      initialValues={branch}
      regions={regions.data}
      saving={update.isPending}
      onFinish={({
        name,
        slug,
        regionId,
        timeZoneId,
        addressLine,
        city,
        postcode,
        phone,
        isActive,
      }) =>
        update.mutate({
          id: branch.id,
          data: {
            name,
            slug: slugOrNull(slug),
            regionId,
            timeZoneId,
            addressLine,
            city,
            postcode,
            phone,
            isActive,
          },
          headers: { 'If-Match': `"${branch.version}"` },
        })
      }
    />
  );
}

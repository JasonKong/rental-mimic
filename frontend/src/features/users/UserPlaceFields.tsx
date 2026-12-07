import { Form, Select } from 'antd';
import { useListRegions } from '../../api/endpoints/regions/regions';
import type { UserRole } from '../../api/model';
import { useBranchOptions } from '../branches/useBranchOptions';
import { userRules } from './userRules';

/** The home branch for staff or the region for a region manager, as the role asks. */
export function UserPlaceFields({ role }: { role: UserRole | undefined }) {
  const branchOptions = useBranchOptions();
  const regions = useListRegions();
  const regionOptions = (regions.data ?? []).map((region) => ({
    value: region.id,
    label: region.name,
  }));

  if (role === 'Staff') {
    return (
      <Form.Item label="Home branch" name="homeBranchId" rules={userRules.homeBranchId}>
        <Select
          options={branchOptions}
          placeholder="Choose a branch"
          showSearch={{ optionFilterProp: 'label' }}
        />
      </Form.Item>
    );
  }

  if (role === 'RegionManager') {
    return (
      <Form.Item label="Region" name="regionId" rules={userRules.regionId}>
        <Select options={regionOptions} placeholder="Choose a region" />
      </Form.Item>
    );
  }

  return null;
}

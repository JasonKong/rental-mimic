import { AssetStatus } from '../../api/model';

export const assetStatusLabels: Record<AssetStatus, string> = {
  InService: 'In service',
  UnderRepair: 'Under repair',
  Retired: 'Retired',
};

export const assetStatusColors: Record<AssetStatus, string | undefined> = {
  InService: 'green',
  UnderRepair: 'orange',
  Retired: undefined,
};

export const assetStatusOptions = Object.values(AssetStatus).map((status) => ({
  value: status,
  label: assetStatusLabels[status],
}));

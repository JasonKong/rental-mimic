import { Tag } from 'antd';
import type { AssetStatus } from '../../api/model';
import { assetStatusColors, assetStatusLabels } from './assetStatus';

export function AssetStatusTag({ status }: { status: AssetStatus }) {
  return <Tag color={assetStatusColors[status]}>{assetStatusLabels[status]}</Tag>;
}

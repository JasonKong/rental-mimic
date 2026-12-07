import { Tag } from 'antd';
import type { TransferStatus } from '../../api/model';
import { transferStatusColors, transferStatusLabels } from './transferFormat';

export function TransferStatusTag({ status }: { status: TransferStatus }) {
  return <Tag color={transferStatusColors[status]}>{transferStatusLabels[status]}</Tag>;
}

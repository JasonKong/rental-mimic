import { Tag } from 'antd';
import { freeLevel, type FreeLevel } from './availabilityFormat';

const colors: Record<FreeLevel, string> = { all: 'green', some: 'gold', none: 'red' };

/** "2 of 3 free", coloured by how much is free. */
export function FreeCount({ free, inService }: { free: number; inService: number }) {
  return <Tag color={colors[freeLevel(free, inService)]}>{`${free} of ${inService} free`}</Tag>;
}

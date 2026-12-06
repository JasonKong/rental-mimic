import { useListBranches } from '../../api/endpoints/branches/branches';
import { pageSizes } from '../../app/listParams';

/** Every branch as a choice for a select, by code: "AKL01 Auckland". */
export function useBranchOptions() {
  const branches = useListBranches({ pageSize: pageSizes.at(-1) });
  return (branches.data?.items ?? []).map((branch) => ({
    value: branch.id,
    label: `${branch.code} ${branch.name}`,
  }));
}

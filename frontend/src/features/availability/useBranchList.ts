import { useListBranches } from '../../api/endpoints/branches/branches';
import type { BranchSummary } from '../../api/model';
import { pageSizes } from '../../app/listParams';

/**
 * Every branch, for a select and for the chosen branch's time zone and region. It shares its
 * request with useBranchOptions.
 */
export function useBranchList() {
  const branches = useListBranches({ pageSize: pageSizes.at(-1) });
  const items = branches.data?.items ?? [];
  return {
    items,
    options: items.map((branch) => ({ value: branch.id, label: `${branch.code} ${branch.name}` })),
    find: (id: number | undefined): BranchSummary | undefined =>
      id === undefined ? undefined : items.find((branch) => branch.id === id),
  };
}

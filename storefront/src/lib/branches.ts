import { getPublicBranch, listPublicBranches } from '@/api/endpoints';
import type { PublicBranch, PublicBranchSummary } from '@/api/model';
import { ApiReadError, cachedRead, isSlug, tags } from './cache';

/** The active branches, by region and then by name. */
export async function getBranches(): Promise<PublicBranchSummary[]> {
  const response = await listPublicBranches(await cachedRead(tags.branches));
  if (response.status !== 200) {
    throw new ApiReadError('the branches', response.status);
  }

  return response.data;
}

/** One active branch with its hours and closures; null when there is no such branch. */
export async function getBranch(slug: string): Promise<PublicBranch | null> {
  if (!isSlug(slug)) {
    return null;
  }

  const response = await getPublicBranch(slug, await cachedRead(tags.branches, tags.branch(slug)));
  if (response.status === 404) {
    return null;
  }

  if (response.status !== 200) {
    throw new ApiReadError(`the branch ${slug}`, response.status);
  }

  return response.data;
}

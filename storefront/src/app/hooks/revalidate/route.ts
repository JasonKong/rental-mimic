import { createHash, timingSafeEqual } from 'node:crypto';
import { revalidateTag } from 'next/cache';
import { knownTags } from '@/lib/cache';

/**
 * The API's notices (M11): drops every cached read that carries one of the tags, so the next visit
 * reads again. Only the API knows the secret (`REVALIDATE_SECRET` here, `Storefront:RevalidateSecret`
 * there). Without a secret set, the hook takes nothing.
 */
export async function POST(request: Request): Promise<Response> {
  const secret = process.env.REVALIDATE_SECRET ?? '';
  if (secret === '' || !sameText(request.headers.get('authorization') ?? '', `Bearer ${secret}`)) {
    return problem(401, 'UNAUTHENTICATED', 'The revalidate secret is missing or wrong.');
  }

  const tags = tagsOf(await request.json().catch(() => null));
  if (tags === null) {
    return problem(
      400,
      'VALIDATION_FAILED',
      `Send { "tags": [...] } with tags from ${knownTags.join(', ')}.`,
    );
  }

  for (const tag of tags) {
    // Not stale-while-revalidate: the next visit waits for a fresh read rather than seeing the old one.
    revalidateTag(tag, { expire: 0 });
  }

  return Response.json({ revalidated: tags });
}

function tagsOf(body: unknown): string[] | null {
  if (typeof body !== 'object' || body === null || !('tags' in body) || !Array.isArray(body.tags)) {
    return null;
  }

  const tags: unknown[] = body.tags;
  if (
    tags.length === 0 ||
    !tags.every((tag) => typeof tag === 'string' && knownTags.includes(tag))
  ) {
    return null;
  }

  return [...new Set(tags as string[])];
}

/** Compares in a time that does not depend on where the texts differ. */
function sameText(given: string, expected: string): boolean {
  const digest = (text: string) => createHash('sha256').update(text).digest();
  return timingSafeEqual(digest(given), digest(expected));
}

function problem(status: number, code: string, title: string): Response {
  return Response.json(
    { status, code, title },
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  );
}

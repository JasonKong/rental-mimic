import type { Metadata } from 'next';
import { ResetForm } from '@/components/account/AuthForms';
import { readId, readText } from '@/lib/account';

export const metadata: Metadata = { title: 'Choose a new password' };

type Search = Promise<Record<string, string | string[] | undefined>>;

/** Opened from the link in the reset email, which carries the login's id and a token. */
export default async function ResetPage({ searchParams }: { searchParams: Search }) {
  const { id, token } = await searchParams;
  return (
    <>
      <h1 className="mb-6 text-3xl font-bold">Choose a new password</h1>
      <ResetForm id={readId(id)} token={readText(token)} />
    </>
  );
}

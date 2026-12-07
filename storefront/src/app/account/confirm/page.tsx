import type { Metadata } from 'next';
import { ConfirmEmail } from '@/components/account/AuthForms';
import { readId, readText } from '@/lib/account';

export const metadata: Metadata = { title: 'Confirm your email' };

type Search = Promise<Record<string, string | string[] | undefined>>;

/** Opened from the link in the confirmation email, which carries the login's id and a token. */
export default async function ConfirmPage({ searchParams }: { searchParams: Search }) {
  const { id, token } = await searchParams;
  return (
    <>
      <h1 className="mb-6 text-3xl font-bold">Confirm your email</h1>
      <ConfirmEmail id={readId(id)} token={readText(token)} />
    </>
  );
}

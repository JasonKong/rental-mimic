import type { Metadata } from 'next';
import { AccountPanel } from '@/components/account/AccountPanel';

export const metadata: Metadata = { title: 'Your account' };

type Search = Promise<Record<string, string | string[] | undefined>>;

export default async function AccountPage({ searchParams }: { searchParams: Search }) {
  const { confirmed } = await searchParams;
  return (
    <>
      <h1 className="mb-6 text-3xl font-bold">Your account</h1>
      <AccountPanel confirmed={confirmed === '1'} />
    </>
  );
}

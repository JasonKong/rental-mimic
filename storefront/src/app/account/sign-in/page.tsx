import type { Metadata } from 'next';
import { SignInForm } from '@/components/account/AuthForms';
import { safeNext } from '@/lib/account';

export const metadata: Metadata = { title: 'Sign in' };

type Search = Promise<Record<string, string | string[] | undefined>>;

export default async function SignInPage({ searchParams }: { searchParams: Search }) {
  const { next } = await searchParams;
  return (
    <>
      <h1 className="mb-6 text-3xl font-bold">Sign in</h1>
      <SignInForm next={safeNext(next)} />
    </>
  );
}

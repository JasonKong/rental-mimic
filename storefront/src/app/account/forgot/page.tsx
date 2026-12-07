import type { Metadata } from 'next';
import { ForgotForm } from '@/components/account/AuthForms';

export const metadata: Metadata = { title: 'Forgot your password' };

export default function ForgotPage() {
  return (
    <>
      <h1 className="mb-2 text-3xl font-bold">Forgot your password?</h1>
      <p className="mb-6">
        Enter your email address, and we will send you a link to choose a new password.
      </p>
      <ForgotForm />
    </>
  );
}

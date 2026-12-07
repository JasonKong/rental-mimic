import type { Metadata } from 'next';
import { RegisterForm } from '@/components/account/AuthForms';

export const metadata: Metadata = { title: 'Open an account' };

export default function RegisterPage() {
  return (
    <>
      <h1 className="mb-2 text-3xl font-bold">Open an account</h1>
      <p className="mb-6">
        An account keeps your details for when you hire. We will email you a link to confirm your
        address.
      </p>
      <RegisterForm />
    </>
  );
}

import type { Metadata } from 'next';
import { pageMetadata } from '@/lib/site';

export const metadata: Metadata = pageMetadata({
  title: 'Privacy',
  description: 'What Mimic Hire, a made-up company, does with the details you give it.',
  path: '/privacy',
});

export default function PrivacyPage() {
  return (
    <article className="max-w-3xl">
      <h1 className="text-3xl font-bold">Privacy</h1>
      <p className="mt-4">
        Mimic Hire is a made-up company in a practice project. This page shows where a real hire
        company would explain what it does with personal information.
      </p>
      <h2 className="mt-8 text-xl font-semibold">What we keep</h2>
      <p className="mt-2">
        Browsing the equipment and branches needs no account, and the site keeps nothing about you
        while you do. An account keeps your name, email address and phone number, and, from the next
        stage of the project, the orders you place. The site emails you only about your account,
        such as to confirm your address or to reset your password.
      </p>
      <p className="mt-2">
        You can close your account on your account page. You can then no longer sign in with it; the
        hire company keeps the customer record its staff use for hires already made.
      </p>
      <h2 className="mt-8 text-xl font-semibold">Cookies</h2>
      <p className="mt-2">
        The site sets no cookies while you browse. Signing in sets one cookie that keeps you signed
        in, and nothing else. Signing out removes it.
      </p>
    </article>
  );
}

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
        while you do. From the next stage of the project, an account will keep your name, email
        address and phone number, and the orders you place.
      </p>
      <h2 className="mt-8 text-xl font-semibold">Cookies</h2>
      <p className="mt-2">
        The site sets no cookies while you browse. Signing in, once accounts exist, will set one
        cookie that keeps you signed in, and nothing else.
      </p>
    </article>
  );
}

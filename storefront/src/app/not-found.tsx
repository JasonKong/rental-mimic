import Link from 'next/link';

export default function NotFound() {
  return (
    <section className="py-12">
      <h1 className="text-3xl font-bold">Page not found</h1>
      <p className="mt-4">
        The page you asked for is not here. It may have moved, or the equipment may no longer be
        listed.
      </p>
      <p className="mt-6">
        <Link href="/equipment" className="font-semibold text-brand-700 underline">
          Browse equipment
        </Link>
      </p>
    </section>
  );
}

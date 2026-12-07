import Link from 'next/link';

export default function HomePage() {
  return (
    <section className="py-12">
      <h1 className="text-4xl font-bold tracking-tight">
        Equipment for the job, from a branch near you
      </h1>
      <p className="mt-4 max-w-2xl text-lg">
        Diggers, lifts, compactors and more, at branches across New Zealand and Australia.
      </p>
      <p className="mt-8 flex gap-4">
        <Link
          href="/equipment"
          className="rounded bg-brand-600 px-5 py-3 font-semibold text-white hover:bg-brand-700"
        >
          Browse equipment
        </Link>
        <Link
          href="/branches"
          className="rounded border border-brand-600 px-5 py-3 font-semibold text-brand-700 hover:bg-brand-50"
        >
          Find a branch
        </Link>
      </p>
    </section>
  );
}

'use client';

export default function ErrorPage({
  reset,
}: {
  error: Error & { digest?: string };
  reset: () => void;
}) {
  return (
    <section className="py-12">
      <h1 className="text-3xl font-bold">Something went wrong</h1>
      <p className="mt-4">The page could not be shown just now. Try again in a moment.</p>
      <p className="mt-6">
        <button
          type="button"
          onClick={reset}
          className="rounded bg-brand-600 px-5 py-3 font-semibold text-white hover:bg-brand-700"
        >
          Try again
        </button>
      </p>
    </section>
  );
}

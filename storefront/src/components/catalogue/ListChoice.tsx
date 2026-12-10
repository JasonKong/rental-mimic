'use client';

import Link from 'next/link';
import { usePathname, useRouter, useSearchParams } from 'next/navigation';
import {
  createContext,
  type FormEvent,
  type ReactNode,
  useContext,
  useEffect,
  useMemo,
  useState,
} from 'react';
import { getPublicBranch, listPublicProductAvailability } from '@/api/endpoints';
import type { PublicBranch, PublicBranchSummary, PublicProductAvailability } from '@/api/model';
import { bandText, hoursOn, joinLocal } from '@/lib/booking';
import { type ListChoice, listHref, productHrefWith, readListChoice } from '@/lib/choice';
import { formatChargeable, formatMoney } from '@/lib/format';

interface Choice {
  choice: ListChoice | null;
  hideNone: boolean;
  /** The bands of this page's products for the choice; null until read or when it cannot be. */
  answers: ReadonlyMap<string, PublicProductAvailability> | null;
  problem: string | null;
}

const ChoiceContext = createContext<Choice>({
  choice: null,
  hideNone: false,
  answers: null,
  problem: null,
});

/**
 * The branch and dates a visitor chose for a list (M18), kept in the address, and what is free
 * then for the page's products, read from the browser so the cached page stays the same for
 * every visitor. A read that fails says so and leaves the list as it is.
 */
export function ListChoiceProvider({ slugs, children }: { slugs: string[]; children: ReactNode }) {
  const search = useSearchParams().toString();
  const { choice, hideNone } = useMemo(() => readListChoice(search), [search]);
  const key = choice ? `${choice.branch}|${choice.from}|${choice.to}|${slugs.join(',')}` : null;
  const [read, setRead] = useState<{
    key: string;
    answers: ReadonlyMap<string, PublicProductAvailability> | null;
    problem: string | null;
  } | null>(null);

  useEffect(() => {
    if (!choice || !key || slugs.length === 0) {
      return;
    }

    let live = true;
    listPublicProductAvailability({ ...choice, product: slugs })
      .then((response) => {
        if (!live) {
          return;
        }

        const status: number = response.status;
        if (response.status === 200) {
          setRead({
            key,
            answers: new Map(response.data.map((answer) => [answer.product, answer])),
            problem: null,
          });
        } else if (status === 400) {
          setRead({ key, answers: null, problem: problemOf(response.data) });
        } else {
          setRead({ key, answers: null, problem: 'We could not check these dates just now.' });
        }
      })
      .catch(() => {
        if (live) {
          setRead({ key, answers: null, problem: 'We could not check these dates just now.' });
        }
      });
    return () => {
      live = false;
    };
    // The choice is new on each render; its key says when it changed.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);

  const current = read && read.key === key ? read : null;
  const value: Choice = {
    choice,
    hideNone,
    answers: current?.answers ?? null,
    problem: current?.problem ?? null,
  };
  return <ChoiceContext.Provider value={value}>{children}</ChoiceContext.Provider>;
}

function problemOf(data: unknown): string {
  const errors = (data as { errors?: Record<string, string[]> } | null)?.errors;
  const first = errors ? Object.values(errors)[0]?.[0] : undefined;
  return first ?? 'Those dates cannot be booked.';
}

/** A list item that disappears when the visitor hides products that are not free and this one is not. */
export function ChoiceItem({ slug, children }: { slug: string; children: ReactNode }) {
  const { hideNone, answers } = useContext(ChoiceContext);
  const hidden = hideNone && answers?.get(slug)?.band === 'None';
  return <li hidden={hidden}>{children}</li>;
}

/** What is free for the choice, and the list price of one unit for it. */
export function ChoiceNote({ slug }: { slug: string }) {
  const { choice, answers, problem } = useContext(ChoiceContext);
  if (!choice) {
    return null;
  }

  const answer = answers?.get(slug);
  if (!answer) {
    return problem ? null : <p className="mt-2 text-sm">Checking those dates…</p>;
  }

  return (
    <p className="mt-2 text-sm">
      <span className="font-semibold">{bandText(answer.band).split('.')[0]}.</span>
      {answer.price && (
        <span className="block">
          {formatMoney(answer.price.total)} for one, for{' '}
          {formatChargeable(answer.price.isHalfDay, answer.price.chargeableDays)} with tax
        </span>
      )}
    </p>
  );
}

/** A link to a product that carries the choice, so the booking panel starts with it. */
export function ChoiceLink({ href, children }: { href: string; children: ReactNode }) {
  const { choice } = useContext(ChoiceContext);
  return (
    <Link
      href={productHrefWith(href, choice)}
      className="text-brand-700 underline hover:text-brand-600"
    >
      {children}
    </Link>
  );
}

/** How many of the page's products the choice hides, and the reason a read failed, if it did. */
export function ChoiceSummary() {
  const { choice, hideNone, answers, problem } = useContext(ChoiceContext);
  if (!choice) {
    return null;
  }

  if (problem) {
    return (
      <p role="alert" className="mt-2 text-sm text-red-800">
        {problem}
      </p>
    );
  }

  const none = answers ? [...answers.values()].filter((a) => a.band === 'None').length : 0;
  if (!hideNone || none === 0) {
    return null;
  }

  return (
    <p aria-live="polite" className="mt-2 text-sm">
      {none === 1 ? '1 product on this page is' : `${none} products on this page are`} hidden
      because {none === 1 ? 'it is' : 'they are'} not available for these dates.
    </p>
  );
}

/** The form that sets the branch and dates, and whether to hide what is not free. Needs JavaScript. */
export function ListChoiceForm({ branches }: { branches: PublicBranchSummary[] }) {
  const router = useRouter();
  const path = usePathname();
  const params = useSearchParams();
  const { choice, hideNone } = readListChoice(params.toString());
  const [branch, setBranch] = useState(choice?.branch ?? '');
  const [pickup, setPickup] = useState(choice?.from.slice(0, 10) ?? '');
  const [back, setBack] = useState(choice?.to.slice(0, 10) ?? '');
  const [hide, setHide] = useState(hideNone);
  const [details, setDetails] = useState<PublicBranch | null>(null);
  const [message, setMessage] = useState('');

  useEffect(() => {
    if (!branch) {
      return;
    }

    let live = true;
    getPublicBranch(branch)
      .then((response) => {
        if (live && response.status === 200) {
          setDetails(response.data);
        }
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [branch]);

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!branch || !pickup || !back) {
      setMessage('Choose a branch, a pickup date and a return date.');
      return;
    }

    if (!details) {
      setMessage('Checking the branch’s hours. Try again in a moment.');
      return;
    }

    const opens = hoursOn(details, pickup);
    const closes = hoursOn(details, back);
    if ('closed' in opens || 'closed' in closes) {
      setMessage('closed' in opens ? opens.closed : (closes as { closed: string }).closed);
      return;
    }

    const from = joinLocal(pickup, opens.opensAt);
    const to = joinLocal(back, closes.closesAt);
    if (!from || !to) {
      setMessage('Choose a pickup date and a return date.');
      return;
    }

    setMessage('');
    router.push(listHref(path, params, { branch, from, to }, hide));
  }

  function clear() {
    setBranch('');
    setPickup('');
    setBack('');
    setMessage('');
    router.push(listHref(path, params, null, false));
  }

  return (
    <form
      onSubmit={submit}
      aria-label="What is free on these dates"
      className="mt-6 flex flex-wrap items-end gap-3 rounded border border-brand-100 p-4"
    >
      <label className="flex flex-col text-sm font-medium">
        Branch
        <select
          value={branch}
          onChange={(event) => setBranch(event.target.value)}
          className="mt-1 rounded border border-brand-600 px-3 py-2 text-base"
        >
          <option value="">Choose a branch</option>
          {branches.map((each) => (
            <option key={each.slug} value={each.slug}>
              {each.name}
            </option>
          ))}
        </select>
      </label>
      <label className="flex flex-col text-sm font-medium">
        Pickup date
        <input
          type="date"
          value={pickup}
          onChange={(event) => setPickup(event.target.value)}
          className="mt-1 rounded border border-brand-600 px-3 py-2 text-base"
        />
      </label>
      <label className="flex flex-col text-sm font-medium">
        Return date
        <input
          type="date"
          value={back}
          min={pickup || undefined}
          onChange={(event) => setBack(event.target.value)}
          className="mt-1 rounded border border-brand-600 px-3 py-2 text-base"
        />
      </label>
      <label className="flex items-center gap-2 pb-2 text-sm">
        <input type="checkbox" checked={hide} onChange={(event) => setHide(event.target.checked)} />
        Hide what is not available
      </label>
      <button
        type="submit"
        className="rounded bg-brand-600 px-4 py-2 font-semibold text-white hover:bg-brand-700"
      >
        Show what is free
      </button>
      {choice && (
        <button type="button" onClick={clear} className="px-2 py-2 underline">
          Clear the dates
        </button>
      )}
      <p className="basis-full text-xs">
        Picking up at the branch’s opening time and returning at its closing time. You can change
        the times when you book.
      </p>
      {message && (
        <p role="alert" className="basis-full text-sm text-red-800">
          {message}
        </p>
      )}
    </form>
  );
}

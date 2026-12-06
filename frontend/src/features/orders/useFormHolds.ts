import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useRef, useState } from 'react';
import { createHold, releaseHold } from '../../api/endpoints/availability/availability';
import type { HoldResponse } from '../../api/model';
import type { QuoteLineInput } from '../quotes/quoteParams';
import { invalidateAvailability } from '../availability/availabilityCache';

export interface HeldLine {
  productId: number;
  hold: HoldResponse;
}

export interface FailedLine {
  productId: number;
  error: unknown;
}

export interface FormHolds {
  holding: boolean;
  held: HeldLine[];
  failed: FailedLine[];
  /** Holds each line's units for the period, after releasing any holds placed before. */
  place(branchId: number, startAt: string, endAt: string, lines: QuoteLineInput[]): Promise<void>;
  /** Releases the holds placed, as when the draft changes or is saved as a quote. */
  release(): Promise<void>;
  /** The holds were converted by confirming the order: there is nothing left to release. */
  forget(): void;
}

function releaseAll(groupIds: string[]): Promise<unknown> {
  // A hold that is gone already (expired, converted) answers as released: nothing to report.
  return Promise.all(groupIds.map((groupId) => releaseHold(groupId).catch(() => undefined)));
}

/**
 * The holds the order form places while staff review an order, so its units are kept for 15
 * minutes and confirming converts them. They are released when the form goes back a step, saves
 * a quote, or is left.
 */
export function useFormHolds(): FormHolds {
  const queryClient = useQueryClient();
  const [holding, setHolding] = useState(false);
  const [held, setHeld] = useState<HeldLine[]>([]);
  const [failed, setFailed] = useState<FailedLine[]>([]);
  const live = useRef<string[]>([]);
  const left = useRef(false);

  useEffect(() => {
    left.current = false;
    return () => {
      left.current = true;
      void releaseAll(live.current);
      live.current = [];
    };
  }, []);

  const release = useCallback(async () => {
    const groupIds = live.current;
    live.current = [];
    setHeld([]);
    setFailed([]);
    if (groupIds.length > 0) {
      await releaseAll(groupIds);
      void invalidateAvailability(queryClient);
    }
  }, [queryClient]);

  const place = useCallback(
    async (branchId: number, startAt: string, endAt: string, lines: QuoteLineInput[]) => {
      await release();
      setHolding(true);
      const results = await Promise.all(
        lines.map(async ({ productId, quantity }) => {
          try {
            const hold = await createHold(
              { branchId, productId, quantity, startAt, endAt },
              { 'Idempotency-Key': crypto.randomUUID() },
            );
            return { productId, hold };
          } catch (error) {
            return { productId, error };
          }
        }),
      );
      const placed = results.filter((result): result is HeldLine => 'hold' in result);
      if (left.current) {
        // The form was left while the holds were placed: nobody will use them.
        void releaseAll(placed.map((line) => line.hold.groupId));
        return;
      }

      live.current = placed.map((line) => line.hold.groupId);
      setHeld(placed);
      setFailed(results.filter((result): result is FailedLine => 'error' in result));
      setHolding(false);
      void invalidateAvailability(queryClient);
    },
    [queryClient, release],
  );

  const forget = useCallback(() => {
    live.current = [];
  }, []);

  return { holding, held, failed, place, release, forget };
}

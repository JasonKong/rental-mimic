import { useEffect, useRef, useState } from 'react';
import { connectBoard, type LiveState } from './boardConnection';

/** A board reads itself again at most this often, however many changes the hub reports. */
export const liveRefetchGapMs = 1_000;

/**
 * Keeps a branch's board live: joins its board on the hub and calls `refetch` when the hub says
 * it changed, at once or, within a second of the last read, once that second is up. Returns
 * whether it is live.
 */
export function useLiveBoard(branchId: number | undefined, refetch: () => void): LiveState {
  const [state, setState] = useState<LiveState>('connecting');
  const refetchRef = useRef(refetch);
  useEffect(() => {
    refetchRef.current = refetch;
  });

  useEffect(() => {
    if (branchId === undefined) return;
    let lastRead = 0;
    let waiting: ReturnType<typeof setTimeout> | undefined;
    const read = () => {
      waiting = undefined;
      lastRead = Date.now();
      refetchRef.current();
    };
    const connection = connectBoard(branchId, {
      onChanged: (changed) => {
        if (changed !== branchId || waiting !== undefined) return;
        const wait = lastRead + liveRefetchGapMs - Date.now();
        if (wait <= 0) read();
        else waiting = setTimeout(read, wait);
      },
      onState: setState,
    });
    return () => {
      clearTimeout(waiting);
      connection.stop();
    };
  }, [branchId]);

  return branchId === undefined ? 'offline' : state;
}

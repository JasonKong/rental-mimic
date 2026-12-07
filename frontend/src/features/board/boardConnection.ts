import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';

/** Under /api, so it has the session cookie and, in development, Vite's proxy. */
export const boardHubPath = '/api/hubs/board';

/** Whether changes reach the board as they happen. */
export type LiveState = 'connecting' | 'live' | 'offline';

export interface BoardConnectionHandlers {
  /** The hub named a branch whose board changed. */
  onChanged: (branchId: number) => void;
  onState: (state: LiveState) => void;
}

export interface BoardConnection {
  stop: () => void;
}

/** Waits between attempts to connect: at once, then 2 s, 10 s, and every 30 s after that. */
export const retryDelays = [0, 2_000, 10_000, 30_000];

const retryDelay = (attempt: number) =>
  retryDelays[Math.min(attempt, retryDelays.length - 1)] ?? 30_000;

/**
 * Connects to the board hub and joins one branch's board. It keeps trying to connect, and after
 * a reconnection joins again and reports a change, since messages may have been missed meanwhile.
 * A join the hub refuses leaves the board not live; the board's own request says why. Tests
 * replace this module (src/test/boardHub.ts).
 */
export function connectBoard(branchId: number, handlers: BoardConnectionHandlers): BoardConnection {
  const connection = new HubConnectionBuilder()
    .withUrl(boardHubPath)
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: (r) => retryDelay(r.previousRetryCount),
    })
    // The board shows whether it is live; SignalR's own console messages would only repeat it.
    .configureLogging(LogLevel.None)
    .build();
  let stopped = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const report = (state: LiveState) => {
    if (!stopped) handlers.onState(state);
  };

  const join = async () => {
    try {
      await connection.invoke('JoinBoard', branchId);
      report('live');
      return true;
    } catch {
      report('offline');
      return false;
    }
  };

  const start = async (attempt: number) => {
    try {
      await connection.start();
    } catch {
      if (stopped) return;
      report('offline');
      timer = setTimeout(() => void start(attempt + 1), retryDelay(attempt + 1));
      return;
    }
    await join();
  };

  connection.on('BoardChanged', (id: number) => {
    if (!stopped) handlers.onChanged(id);
  });
  connection.onreconnecting(() => report('connecting'));
  connection.onreconnected(() => {
    void join().then((joined) => {
      if (joined && !stopped) handlers.onChanged(branchId);
    });
  });
  connection.onclose(() => report('offline'));

  report('connecting');
  void start(0);
  return {
    stop: () => {
      stopped = true;
      clearTimeout(timer);
      void connection.stop();
    },
  };
}

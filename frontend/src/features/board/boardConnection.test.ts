import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { LiveState } from './boardConnection';

/** What the tests drive of a SignalR connection. */
interface FakeConnection {
  start: ReturnType<typeof vi.fn<() => Promise<void>>>;
  stop: ReturnType<typeof vi.fn<() => Promise<void>>>;
  invoke: ReturnType<typeof vi.fn<(method: string, branchId: number) => Promise<void>>>;
  message: (branchId: number) => void;
  reconnecting: () => void;
  reconnected: () => void;
  closed: () => void;
}

const signalr = vi.hoisted(() => ({ connections: [] as FakeConnection[], startFails: false }));

vi.mock('@microsoft/signalr', () => {
  class Connection {
    start = vi.fn(() =>
      signalr.startFails ? Promise.reject(new Error('Failed to fetch')) : Promise.resolve(),
    );
    stop = vi.fn(() => Promise.resolve());
    invoke = vi.fn<(method: string, branchId: number) => Promise<void>>(() => Promise.resolve());
    message: (branchId: number) => void = () => {};
    reconnecting: () => void = () => {};
    reconnected: () => void = () => {};
    closed: () => void = () => {};
    on(_name: string, handler: (branchId: number) => void) {
      this.message = handler;
    }
    onreconnecting(handler: () => void) {
      this.reconnecting = handler;
    }
    onreconnected(handler: () => void) {
      this.reconnected = handler;
    }
    onclose(handler: () => void) {
      this.closed = handler;
    }
  }
  class HubConnectionBuilder {
    withUrl() {
      return this;
    }
    withAutomaticReconnect() {
      return this;
    }
    configureLogging() {
      return this;
    }
    build() {
      const connection = new Connection();
      signalr.connections.push(connection);
      return connection;
    }
  }
  return { HubConnectionBuilder, LogLevel: { None: 6 } };
});

// src/test/setup.ts replaces the module for every other test.
const { connectBoard } =
  await vi.importActual<typeof import('./boardConnection')>('./boardConnection');

function connect(branchId = 10) {
  const states: LiveState[] = [];
  const changes: number[] = [];
  const board = connectBoard(branchId, {
    onChanged: (id) => changes.push(id),
    onState: (state) => states.push(state),
  });
  const connection = signalr.connections.at(-1);
  if (!connection) throw new Error('No connection was built.');
  return { board, connection, states, changes };
}

describe('the board hub connection', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    signalr.connections.length = 0;
    signalr.startFails = false;
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it("joins the branch's board once connected, and passes on the hub's messages", async () => {
    const { connection, states, changes } = connect();
    await vi.runAllTimersAsync();

    expect(connection.invoke).toHaveBeenCalledWith('JoinBoard', 10);
    expect(states).toEqual(['connecting', 'live']);
    connection.message(10);
    connection.message(11);
    expect(changes).toEqual([10, 11]);
  });

  it('joins again after a reconnection and reports a change, for what it may have missed', async () => {
    const { connection, states, changes } = connect();
    await vi.runAllTimersAsync();

    connection.reconnecting();
    connection.reconnected();
    await vi.runAllTimersAsync();

    expect(connection.invoke).toHaveBeenCalledTimes(2);
    expect(states).toEqual(['connecting', 'live', 'connecting', 'live']);
    expect(changes).toEqual([10]);
  });

  it('keeps trying to connect: at once, then after 2 s, 10 s and every 30 s', async () => {
    signalr.startFails = true;
    const { connection, states } = connect();
    await vi.advanceTimersByTimeAsync(0);
    expect(connection.start).toHaveBeenCalledTimes(1);

    await vi.advanceTimersByTimeAsync(2_000);
    expect(connection.start).toHaveBeenCalledTimes(2);
    await vi.advanceTimersByTimeAsync(10_000);
    expect(connection.start).toHaveBeenCalledTimes(3);
    await vi.advanceTimersByTimeAsync(30_000);
    await vi.advanceTimersByTimeAsync(30_000);
    expect(connection.start).toHaveBeenCalledTimes(5);
    expect(states.at(-1)).toBe('offline');

    signalr.startFails = false;
    await vi.advanceTimersByTimeAsync(30_000);
    expect(states.at(-1)).toBe('live');
  });

  it('is not live when the hub refuses the board, and does not ask again', async () => {
    const { connection, states } = connect();
    connection.invoke.mockRejectedValue(
      new Error('Only people who work at this branch can see its board.'),
    );
    await vi.runAllTimersAsync();
    await vi.advanceTimersByTimeAsync(60_000);

    expect(states).toEqual(['connecting', 'offline']);
    expect(connection.start).toHaveBeenCalledTimes(1);
    expect(connection.invoke).toHaveBeenCalledTimes(1);
  });

  it('reports nothing once stopped', async () => {
    const { board, connection, states, changes } = connect();
    await vi.runAllTimersAsync();

    board.stop();
    connection.message(10);
    connection.closed();

    expect(connection.stop).toHaveBeenCalled();
    expect(states).toEqual(['connecting', 'live']);
    expect(changes).toEqual([]);
  });
});

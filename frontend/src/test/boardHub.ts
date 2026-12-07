import type {
  BoardConnection,
  BoardConnectionHandlers,
  LiveState,
} from '../features/board/boardConnection';

interface OpenBoard {
  branchId: number;
  handlers: BoardConnectionHandlers;
}

/**
 * Stands in for the board hub in every test (src/test/setup.ts): an open board connects at once
 * in `state`, and `changed` reaches every open board, as the hub's message would.
 */
export const boardHub = {
  state: 'live' as LiveState,
  open: new Set<OpenBoard>(),
  changed(branchId: number) {
    for (const board of this.open) board.handlers.onChanged(branchId);
  },
  /** The branches whose boards are open. */
  branches() {
    return [...this.open].map((board) => board.branchId);
  },
  reset() {
    this.state = 'live';
    this.open.clear();
  },
};

export const boardHubPath = '/api/hubs/board';

export const retryDelays = [0];

export function connectBoard(branchId: number, handlers: BoardConnectionHandlers): BoardConnection {
  const board = { branchId, handlers };
  boardHub.open.add(board);
  handlers.onState(boardHub.state);
  return { stop: () => boardHub.open.delete(board) };
}

import { readId } from '../../app/listParams';
import { readDate } from '../availability/availabilityParams';

/** The branch board as the URL keeps it. With no date, the board is for today at the branch. */
export interface BoardView {
  branchId?: number;
  date?: string;
}

export function readBoardView(params: URLSearchParams): BoardView {
  return { branchId: readId(params.get('branchId')), date: readDate(params.get('date')) };
}

export function writeBoardView(view: BoardView): URLSearchParams {
  const params = new URLSearchParams();
  if (view.branchId !== undefined) {
    params.set('branchId', String(view.branchId));
  }

  if (view.date !== undefined) {
    params.set('date', view.date);
  }

  return params;
}

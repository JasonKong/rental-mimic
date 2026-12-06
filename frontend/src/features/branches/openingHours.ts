import type { DayHours, DayOfWeek, WeekHours } from '../../api/model';
import type { FieldNamePath } from '../../app/errors';

/** The grid's rows, Monday first, as the API orders the week. */
export const weekDays: DayOfWeek[] = [
  'Monday',
  'Tuesday',
  'Wednesday',
  'Thursday',
  'Friday',
  'Saturday',
  'Sunday',
];

/** One row of the hours grid. Times are `HH:mm`, as a time input gives them. */
export interface DayRow {
  dayOfWeek: DayOfWeek;
  open: boolean;
  opensAt: string;
  closesAt: string;
}

/** What a day that is switched to open starts with. */
export const defaultOpensAt = '08:00';
export const defaultClosesAt = '17:00';

/** `08:30:00` from the API becomes `08:30`. */
function toInputTime(time: string): string {
  return time.slice(0, 5);
}

/** Seven rows from the API's week, which lists only the days the branch opens. */
export function toRows(week: WeekHours): DayRow[] {
  return weekDays.map((dayOfWeek) => {
    const day = week.days.find((d) => d.dayOfWeek === dayOfWeek);
    return day
      ? {
          dayOfWeek,
          open: true,
          opensAt: toInputTime(day.opensAt),
          closesAt: toInputTime(day.closesAt),
        }
      : { dayOfWeek, open: false, opensAt: defaultOpensAt, closesAt: defaultClosesAt };
  });
}

/**
 * The week to send: the open rows only, with whole-minute times. `rowOf[i]` is the grid row
 * that `days[i]` came from, so a field error on `days[i]` can be shown on the right row.
 */
export function toWeek(rows: DayRow[]): { week: WeekHours; rowOf: number[] } {
  const days: DayHours[] = [];
  const rowOf: number[] = [];
  rows.forEach((row, index) => {
    if (row.open) {
      days.push({
        dayOfWeek: row.dayOfWeek,
        opensAt: `${row.opensAt}:00`,
        closesAt: `${row.closesAt}:00`,
      });
      rowOf.push(index);
    }
  });

  return { week: { days }, rowOf };
}

/**
 * Moves `days[i]...` in an API field error to the grid row it came from. An index that was not
 * sent becomes plain `days`, which no grid field takes, so its message is still shown.
 */
export function toRowField(rowOf: number[]): (path: FieldNamePath) => FieldNamePath {
  return (path) => {
    const [field, index, ...rest] = path;
    if (field !== 'days' || typeof index !== 'number') {
      return path;
    }

    const row = rowOf[index];
    return row === undefined ? ['days'] : ['days', row, ...rest];
  };
}

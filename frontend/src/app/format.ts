const percent = new Intl.NumberFormat('en-NZ', { style: 'percent', maximumFractionDigits: 2 });

/** 0.15 becomes "15%". Formatting only: the rate itself comes from the API. */
export function formatRate(rate: number): string {
  return percent.format(rate);
}

const plainNumber = new Intl.NumberFormat('en-NZ', { maximumFractionDigits: 2 });

const calendarDate = new Intl.DateTimeFormat('en-NZ', {
  timeZone: 'UTC',
  day: 'numeric',
  month: 'short',
  year: 'numeric',
});

/** "1 Jul 2027" for the calendar date 2027-07-01, wherever the browser is. */
export function formatCalendarDate(date: string): string {
  return calendarDate.format(new Date(`${date}T00:00:00Z`));
}

/** A percentage the API gives in percent: 12.5 becomes "12.5%". Formatting only. */
export function formatPercent(percent: number): string {
  return `${plainNumber.format(percent)}%`;
}

/** 90 becomes "1 h 30 min"; 0 becomes "None". */
export function formatMinutes(minutes: number): string {
  if (minutes === 0) {
    return 'None';
  }

  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return [hours > 0 ? `${hours} h` : '', rest > 0 ? `${rest} min` : ''].filter(Boolean).join(' ');
}

/**
 * An instant as the clock on the wall at `timeZone` shows it, with the zone, for example
 * "2 Mar 2027, 10:00 am (Pacific/Auckland)". The UI shows a branch's times in its own zone.
 */
export function formatInstant(instant: string, timeZone: string): string {
  const local = new Intl.DateTimeFormat('en-NZ', {
    dateStyle: 'medium',
    timeStyle: 'short',
    timeZone,
  }).format(new Date(instant));
  return `${local} (${timeZone})`;
}

const localInstant = new Intl.DateTimeFormat('en-NZ', {
  dateStyle: 'medium',
  timeStyle: 'medium',
});

/** An instant on the browser's own clock, for example "1 Mar 2027, 10:00:00 pm". */
export function formatLocalInstant(instant: string): string {
  return localInstant.format(new Date(instant));
}

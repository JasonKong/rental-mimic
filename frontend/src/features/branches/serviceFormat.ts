/** "93 days overdue", "due today" or "due in 27 days". */
export function describeDue(daysOverdue: number): string {
  if (daysOverdue > 0) {
    return `${daysOverdue} ${daysOverdue === 1 ? 'day' : 'days'} overdue`;
  }

  return daysOverdue === 0
    ? 'Due today'
    : `Due in ${-daysOverdue} ${daysOverdue === -1 ? 'day' : 'days'}`;
}

/** A local date-time a number of minutes later, as the API takes it: whole minutes, no offset. */
export function addMinutes(local: string, minutes: number): string {
  return new Date(new Date(`${local}:00Z`).getTime() + minutes * 60_000).toISOString().slice(0, 16);
}

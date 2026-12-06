const percent = new Intl.NumberFormat('en-NZ', { style: 'percent', maximumFractionDigits: 2 });

/** 0.15 becomes "15%". Formatting only: the rate itself comes from the API. */
export function formatRate(rate: number): string {
  return percent.format(rate);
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

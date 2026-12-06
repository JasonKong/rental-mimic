const percent = new Intl.NumberFormat('en-NZ', { style: 'percent', maximumFractionDigits: 2 });

/** 0.15 becomes "15%". Formatting only: the rate itself comes from the API. */
export function formatRate(rate: number): string {
  return percent.format(rate);
}

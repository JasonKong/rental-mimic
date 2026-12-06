/** Paging and ids as list pages keep them in the URL. */
export const defaultPageSize = 20;
export const pageSizes = [10, 20, 50, 100];

const positiveInteger = /^[1-9][0-9]{0,8}$/;

/** A positive whole number, or undefined for anything else. */
export function readId(value: string | null): number | undefined {
  return value !== null && positiveInteger.test(value) ? Number(value) : undefined;
}

/** `true`, `false`, or undefined for anything else. */
export function readBoolean(value: string | null): boolean | undefined {
  return value === 'true' ? true : value === 'false' ? false : undefined;
}

/** The page size from the URL, if it is one of the sizes offered. */
export function readPageSize(value: string | null): number {
  const size = readId(value);
  return size !== undefined && pageSizes.includes(size) ? size : defaultPageSize;
}

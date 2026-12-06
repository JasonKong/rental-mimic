import type { QuoteRequest } from '../../api/model';
import { readId } from '../../app/listParams';
import { readLocalMinute } from '../availability/availabilityParams';

/** As the API allows: 1 to 50 lines, each product once, 1 to 20 units each. */
export const maxLines = 50;
export const maxQuantity = 20;

export interface QuoteLineInput {
  productId: number;
  quantity: number;
}

/** The quote calculator's inputs, as the URL keeps them: `line=50x2` for 2 of product 50. */
export interface QuoteInputs {
  branchId?: number;
  customerId?: number;
  from?: string;
  to?: string;
  lines: QuoteLineInput[];
}

const linePattern = /^([1-9][0-9]{0,8})x([1-9][0-9]?)$/;

/** The lines in the URL, leaving out any that are malformed, out of range or repeated. */
function readLines(values: string[]): QuoteLineInput[] {
  const lines: QuoteLineInput[] = [];
  for (const value of values) {
    const match = linePattern.exec(value);
    if (!match) {
      continue;
    }

    const productId = Number(match[1]);
    const quantity = Number(match[2]);
    if (quantity <= maxQuantity && !lines.some((line) => line.productId === productId)) {
      lines.push({ productId, quantity });
    }
  }

  return lines.slice(0, maxLines);
}

export function readQuoteInputs(params: URLSearchParams): QuoteInputs {
  return {
    branchId: readId(params.get('branchId')),
    customerId: readId(params.get('customerId')),
    from: readLocalMinute(params.get('from')),
    to: readLocalMinute(params.get('to')),
    lines: readLines(params.getAll('line')),
  };
}

export function writeQuoteInputs(inputs: QuoteInputs): URLSearchParams {
  const params = new URLSearchParams();
  const set = (key: string, value: string | number | undefined) => {
    if (value !== undefined) {
      params.set(key, String(value));
    }
  };
  set('branchId', inputs.branchId);
  set('customerId', inputs.customerId);
  set('from', inputs.from);
  set('to', inputs.to);
  for (const line of inputs.lines) {
    params.append('line', `${line.productId}x${line.quantity}`);
  }

  return params;
}

/**
 * The request for POST /api/pricing/quote, or undefined until there is a branch, a period that
 * ends after it starts, and a product.
 */
export function toQuoteRequest(inputs: QuoteInputs): QuoteRequest | undefined {
  const { branchId, from, to, lines } = inputs;
  if (branchId === undefined || from === undefined || to === undefined || to <= from) {
    return undefined;
  }

  if (lines.length === 0) {
    return undefined;
  }

  return {
    branchId,
    pickupAt: from,
    returnAt: to,
    lines,
    ...(inputs.customerId !== undefined && { customerId: inputs.customerId }),
  };
}

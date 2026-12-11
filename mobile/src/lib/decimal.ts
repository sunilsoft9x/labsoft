// Copied from frontend/src/lib/decimal.ts (T-37). Keep the two in step.
const QUANTITY_PATTERN = /^(\d+)(?:\.(\d{1,3}))?$/;

/**
 * Parses a non-negative quantity string (up to 3 decimal places) into integer thousandths
 * without IEEE-754 floating-point rounding drift. Returns null if invalid.
 */
export function parseQuantityThousandths(raw: string): number | null {
  const trimmed = raw.trim();
  if (!trimmed) {
    return null;
  }

  const match = QUANTITY_PATTERN.exec(trimmed);
  if (!match) {
    return null;
  }

  const whole = Number(match[1]);
  const fracPadded = (match[2] ?? '').padEnd(3, '0');
  const frac = Number(fracPadded);
  const thousandths = whole * 1000 + frac;
  if (!Number.isSafeInteger(thousandths)) {
    return null;
  }
  return thousandths;
}

/**
 * Formats integer thousandths as a fixed 3-decimal string (matching server numeric(12,3) JSON format).
 */
export function formatQuantity(thousandths: number): string {
  if (!Number.isSafeInteger(thousandths) || thousandths < 0) {
    throw new RangeError('Quantity thousandths must be a non-negative safe integer.');
  }
  const whole = Math.floor(thousandths / 1000);
  const frac = String(thousandths % 1000).padStart(3, '0');
  return `${whole}.${frac}`;
}

/**
 * Validates a user-entered quantity string against whether the unit allows fractional amounts.
 */
export function isValidQuantity(raw: string, allowsFraction: boolean): boolean {
  const thousandths = parseQuantityThousandths(raw);
  if (thousandths === null || thousandths <= 0) {
    return false;
  }
  if (!allowsFraction && thousandths % 1000 !== 0) {
    return false;
  }
  return true;
}

/**
 * Validates a non-negative user-entered quantity string (0 allowed, e.g. for consumable settlement).
 */
export function isValidNonNegativeQuantity(raw: string, allowsFraction: boolean): boolean {
  const thousandths = parseQuantityThousandths(raw);
  if (thousandths === null || thousandths < 0) {
    return false;
  }
  if (!allowsFraction && thousandths % 1000 !== 0) {
    return false;
  }
  return true;
}

/**
 * Computes outstanding quantity (issued - returned - consumed - incident) using integer thousandths.
 */
export function computeLineOutstanding(
  issued: number | string,
  returned: number | string,
  consumed: number | string,
  incident: number | string,
): string {
  const issuedT = parseQuantityThousandths(String(issued)) ?? 0;
  const returnedT = parseQuantityThousandths(String(returned)) ?? 0;
  const consumedT = parseQuantityThousandths(String(consumed)) ?? 0;
  const incidentT = parseQuantityThousandths(String(incident)) ?? 0;
  return formatQuantity(Math.max(0, issuedT - returnedT - consumedT - incidentT));
}

/**
 * Normalizes a valid decimal quantity string for display without changing its numeric value.
 */
export function formatDisplayQuantity(raw: string): string {
  const thousandths = parseQuantityThousandths(raw);
  return thousandths === null ? raw : formatQuantity(thousandths);
}

/**
 * Subtracts two valid non-negative decimal quantity strings using integer thousandths.
 * Returns null if either value is invalid or b > a.
 */
export function subtractQuantities(a: string, b: string): string | null {
  const aT = parseQuantityThousandths(a);
  const bT = parseQuantityThousandths(b);
  if (aT === null || bT === null || bT > aT) {
    return null;
  }
  return formatQuantity(aT - bT);
}

/**
 * Adds two valid non-negative decimal quantity strings using integer thousandths.
 */
export function addQuantities(a: string, b: string): string | null {
  const aT = parseQuantityThousandths(a);
  const bT = parseQuantityThousandths(b);
  if (aT === null || bT === null) {
    return null;
  }
  return formatQuantity(aT + bT);
}

/**
 * Normalizes a non-negative quantity value returned by the API (number or string)
 * into a 3-decimal display string using integer thousandths.
 */
export function formatApiQuantity(value: number | string | null | undefined): string {
  if (value === null || value === undefined) {
    return '—';
  }
  return formatDisplayQuantity(String(value));
}

/**
 * Formats a signed delta quantity (positive, zero, or negative) using integer thousandths.
 */
export function formatSignedApiQuantity(value: number | string): string {
  const raw = String(value).trim();
  if (!raw) {
    return '0.000';
  }
  const isNegative = raw.startsWith('-');
  const unsigned = isNegative ? raw.slice(1) : raw.startsWith('+') ? raw.slice(1) : raw;
  const thousandths = parseQuantityThousandths(unsigned);
  if (thousandths === null) {
    return raw;
  }
  if (thousandths === 0) {
    return '0.000';
  }
  return `${isNegative ? '-' : '+'}${formatQuantity(thousandths)}`;
}

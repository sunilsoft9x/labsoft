import type { LabIssueLine, MeLab, MeResponse, StudentLookup } from '../api/types';
import { computeLineOutstanding, parseQuantityThousandths } from './decimal';
import { shortQuantity } from './qty';

/** Guide 6.5: issue and return change stock, so they need the server. Reads may come from cache. */
export function canMutate(online: boolean | null): boolean {
  return online === true;
}

export const PERMS = {
  issue: 'issue.hourly',
  return: 'return.process',
  audit: 'audit.stocktake',
} as const;

/** Counter actions need the permission in full for this lab (same rule as the web /desk), or SuperAdmin. */
export function can(me: MeResponse | null | undefined, lab: MeLab | null | undefined, permission: string): boolean {
  if (!me || !lab) return false;
  return me.isSuperAdmin || lab.permissions[permission] === 'full';
}

export function holdsMessage(student: StudentLookup): string | null {
  if (student.activeHolds.length === 0) return null;
  return `${student.fullName} has ${student.activeHolds.length} active hold(s). Clear them on the web before issuing.`;
}

export function outstanding(line: LabIssueLine): string {
  return trim(computeLineOutstanding(
    line.quantityIssued,
    line.quantityReturned,
    line.quantityConsumed,
    line.quantityIncident,
  ));
}

const trim = (value: string) => shortQuantity(parseQuantityThousandths(value) ?? 0);

export function isOpenLine(line: LabIssueLine): boolean {
  return (parseQuantityThousandths(outstanding(line)) ?? 0) > 0;
}

/** Roll numbers are 10 digits (the same check the scan endpoint uses for ID cards). */
export function isRollNumber(value: string): boolean {
  return /^\d{10}$/.test(value.trim());
}

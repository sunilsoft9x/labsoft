import type { LabIssueLine, MeLab, MeResponse } from '../api/types';
import { can, canMutate, isOpenLine, isRollNumber, outstanding, PERMS } from './rules';
import { createScanGate } from './scanGate';

const lab = { id: 'l1', permissions: { 'issue.hourly': 'full', 'return.process': 'view', 'audit.stocktake': 'fallback' } } as unknown as MeLab;
const me = { isSuperAdmin: false, labs: [lab] } as unknown as MeResponse;

describe('offline rule', () => {
  it('issue and return are allowed only when the phone is known to be online', () => {
    expect(canMutate(true)).toBe(true);
    expect(canMutate(false)).toBe(false);
    expect(canMutate(null)).toBe(false);
  });
});

describe('permissions', () => {
  it('counter actions need the permission in full (view and fallback are not enough)', () => {
    expect(can(me, lab, PERMS.issue)).toBe(true);
    expect(can(me, lab, PERMS.return)).toBe(false);
    expect(can(me, lab, PERMS.audit)).toBe(false);
    expect(can({ ...me, isSuperAdmin: true }, lab, PERMS.return)).toBe(true);
    expect(can(null, lab, PERMS.issue)).toBe(false);
  });
});

describe('return lines', () => {
  const line = { quantityIssued: '10.000', quantityReturned: '4', quantityConsumed: 0, quantityIncident: '1' } as LabIssueLine;
  it('outstanding = issued - returned - consumed - incident', () => {
    expect(outstanding(line)).toBe('5');
    expect(isOpenLine(line)).toBe(true);
    expect(isOpenLine({ ...line, quantityReturned: '9' })).toBe(false);
  });
});

describe('scan gate', () => {
  it('lets a code through once while it stays in view, and again after a pause', () => {
    let t = 0;
    const gate = createScanGate(1500, () => t);
    expect(gate('A')).toBe(true);
    t = 100;
    expect(gate('A')).toBe(false);
    t = 200;
    expect(gate('B')).toBe(true);
    t = 300;
    expect(gate('A')).toBe(true);
    t = 2000;
    expect(gate('A')).toBe(true);
  });

  it('accepts only 10-digit roll numbers', () => {
    expect(isRollNumber('2110990001')).toBe(true);
    expect(isRollNumber(' 2110990001 ')).toBe(true);
    expect(isRollNumber('LS1:I:X')).toBe(false);
  });
});

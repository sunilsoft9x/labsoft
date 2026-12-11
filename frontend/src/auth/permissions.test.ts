import { describe, expect, it } from 'vitest';
import { MeLab, MeResponse } from '../api/types';
import { getDefaultRoute, getNavigationItems } from './permissions';

function makeLab(permissions: MeLab['permissions']): MeLab {
  return {
    id: 'lab-1',
    name: 'IoT Lab',
    departmentId: 'dept-1',
    inchargeAvailable: true,
    permissions,
  };
}

describe('role-aware navigation from /api/me', () => {
  it('shows only student portal to student identities', () => {
    const student: MeResponse = {
      id: 'stu-1',
      kind: 'student',
      email: 'seed.student1@chitkara.edu.in',
      name: 'Seed Student 1',
      isSuperAdmin: false,
      labs: [],
    };

    const nav = getNavigationItems(student, null);
    expect(nav.map((item) => item.path)).toEqual(['/student']);
    expect(getDefaultRoute(student, null)).toBe('/student');
  });

  it('limits Lab Attendant navigation to counter, items, storage, and stocktake', () => {
    const lab = makeLab({
      'issue.hourly': 'full',
      'return.process': 'full',
      'incident.report': 'full',
      'audit.stocktake': 'full',
    });
    const attendant: MeResponse = {
      id: 'staff-1',
      kind: 'staff',
      email: 'seed.attendant@chitkara.edu.in',
      name: 'Seed Lab Attendant',
      isSuperAdmin: false,
      labs: [lab],
    };

    const paths = getNavigationItems(attendant, lab).map((item) => item.path);
    expect(paths).toEqual(['/desk', '/desk/returns', '/items', '/storage', '/stocktake']);
    expect(getDefaultRoute(attendant, lab)).toBe('/desk');
  });

  it('shows Department Head department, admin, approvals, and reports without counter desk', () => {
    const lab = makeLab({
      'labs.manage': 'full',
      'staff.manage': 'full',
      'settings.edit': 'full',
      'reports.export': 'full',
      'issue.hourly': 'view',
      'return.process': 'view',
      'issue.days.approve': 'fallback',
      'incident.approve': 'fallback',
      'po.approve': 'fallback',
    });
    const head: MeResponse = {
      id: 'staff-2',
      kind: 'staff',
      email: 'seed.department-head@chitkara.edu.in',
      name: 'Seed Department Head',
      isSuperAdmin: false,
      labs: [lab],
    };

    const paths = getNavigationItems(head, lab).map((item) => item.path);
    expect(paths).not.toContain('/desk');
    expect(paths).not.toContain('/desk/returns');
    expect(paths).toContain('/approvals');
    expect(paths).toContain('/department');
    expect(paths).toContain('/admin');
    expect(paths).toContain('/reports');
    expect(getDefaultRoute(head, lab)).toBe('/department');
  });
  it('shows CSV Import to SuperAdmin, Admin and Lab Incharge only', () => {
    const base = { kind: 'staff' as const, email: 'x@chitkara.edu.in', name: 'X', isSuperAdmin: false };
    const inchargeLab: MeLab = { ...makeLab({ 'issue.hourly': 'full' }), role: 'LabIncharge' };
    const instructorLab: MeLab = { ...makeLab({ 'issue.hourly': 'full' }), role: 'LabInstructor' };

    const admin: MeResponse = { ...base, id: 'a', isAdmin: true, labs: [] };
    expect(getNavigationItems(admin, null).map((item) => item.path)).toEqual(['/imports']);
    expect(getDefaultRoute(admin, null)).toBe('/imports');

    const incharge: MeResponse = { ...base, id: 'i', labs: [inchargeLab] };
    expect(getNavigationItems(incharge, inchargeLab).map((item) => item.path)).toContain('/imports');

    const instructor: MeResponse = { ...base, id: 'n', labs: [instructorLab] };
    expect(getNavigationItems(instructor, instructorLab).map((item) => item.path)).not.toContain('/imports');
  });
});

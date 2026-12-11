import { MeLab, MeResponse, PermissionMode } from '../api/types';

export interface NavItem {
  path: string;
  label: string;
  section: 'counter' | 'operations' | 'admin' | 'student';
}

export type RouteAccessRule =
  | { kind: 'student' }
  | { kind: 'staff-any' }
  | { kind: 'registry-import' }
  | { kind: 'superadmin-or-perm'; permissions: string[]; modes: PermissionMode[] }
  | { kind: 'perm'; permissions: string[]; modes: PermissionMode[] };

export interface RouteDefinition extends NavItem {
  access: RouteAccessRule;
}

export const ROUTE_DEFINITIONS: RouteDefinition[] = [
  {
    path: '/desk',
    label: 'Counter Desk',
    section: 'counter',
    access: { kind: 'superadmin-or-perm', permissions: ['issue.hourly'], modes: ['full'] },
  },
  {
    path: '/desk/returns',
    label: 'Returns',
    section: 'counter',
    access: { kind: 'superadmin-or-perm', permissions: ['return.process'], modes: ['full'] },
  },
  {
    path: '/approvals',
    label: 'Approvals',
    section: 'operations',
    access: {
      kind: 'superadmin-or-perm',
      permissions: ['issue.days.approve', 'incident.approve', 'po.approve'],
      modes: ['full', 'fallback'],
    },
  },
  {
    path: '/items',
    label: 'Items',
    section: 'operations',
    access: { kind: 'staff-any' },
  },
  {
    path: '/storage',
    label: 'Storage',
    section: 'operations',
    access: { kind: 'staff-any' },
  },
  {
    path: '/purchase-orders',
    label: 'Purchase Orders',
    section: 'operations',
    access: {
      kind: 'superadmin-or-perm',
      permissions: ['po.request', 'po.receive', 'po.approve'],
      modes: ['full', 'fallback'],
    },
  },
  {
    path: '/stocktake',
    label: 'Stocktake',
    section: 'operations',
    access: { kind: 'superadmin-or-perm', permissions: ['audit.stocktake'], modes: ['full'] },
  },
  {
    path: '/reports',
    label: 'Reports',
    section: 'operations',
    access: { kind: 'superadmin-or-perm', permissions: ['reports.export'], modes: ['full'] },
  },
  {
    path: '/settings/lab',
    label: 'Lab Settings',
    section: 'admin',
    access: { kind: 'superadmin-or-perm', permissions: ['settings.edit'], modes: ['full'] },
  },
  {
    path: '/department',
    label: 'Department',
    section: 'admin',
    access: { kind: 'superadmin-or-perm', permissions: ['labs.manage'], modes: ['full'] },
  },
  {
    path: '/admin',
    label: 'Admin',
    section: 'admin',
    access: {
      kind: 'superadmin-or-perm',
      permissions: ['departments.manage', 'labs.manage', 'staff.manage'],
      modes: ['full'],
    },
  },
  {
    path: '/imports',
    label: 'CSV Import',
    section: 'admin',
    access: { kind: 'registry-import' },
  },
  {
    path: '/student',
    label: 'My Loans',
    section: 'student',
    access: { kind: 'student' },
  },
];

export function hasLabPermission(
  lab: MeLab | null | undefined,
  permission: string,
  allowedModes: PermissionMode[] = ['full'],
): boolean {
  if (!lab) {
    return false;
  }
  const mode = lab.permissions[permission];
  return mode !== undefined && allowedModes.includes(mode);
}

export function getApprovalCapability(
  me: MeResponse | null | undefined,
  lab: MeLab | null | undefined,
  permission: string,
): { allowed: boolean; isFallback: boolean; waitingForAbsence: boolean } {
  if (!me || !lab) {
    return { allowed: false, isFallback: false, waitingForAbsence: false };
  }
  if (me.isSuperAdmin || hasLabPermission(lab, permission, ['full'])) {
    return { allowed: true, isFallback: false, waitingForAbsence: false };
  }
  if (hasLabPermission(lab, permission, ['fallback'])) {
    if (!lab.inchargeAvailable) {
      return { allowed: true, isFallback: true, waitingForAbsence: false };
    }
    return { allowed: false, isFallback: false, waitingForAbsence: true };
  }
  return { allowed: false, isFallback: false, waitingForAbsence: false };
}

export function canAccessRule(
  me: MeResponse | null | undefined,
  activeLab: MeLab | null | undefined,
  rule: RouteAccessRule,
): boolean {
  if (!me) {
    return false;
  }

  if (rule.kind === 'student') {
    return me.kind === 'student';
  }

  if (me.kind !== 'staff') {
    return false;
  }

  if (rule.kind === 'staff-any') {
    return me.isSuperAdmin || me.labs.length > 0;
  }

  if (rule.kind === 'registry-import') {
    // Spec 3.2a: SuperAdmin and Admin import staff and students; a Lab Incharge imports students (add/update only).
    return me.isSuperAdmin || Boolean(me.isAdmin) || me.labs.some((lab) => lab.role === 'LabIncharge');
  }

  if (rule.kind === 'superadmin-or-perm' && me.isSuperAdmin) {
    return true;
  }

  return rule.permissions.some((perm) => hasLabPermission(activeLab, perm, rule.modes));
}

export function getNavigationItems(
  me: MeResponse | null | undefined,
  activeLab: MeLab | null | undefined,
): NavItem[] {
  if (!me) {
    return [];
  }
  return ROUTE_DEFINITIONS.filter((route) => canAccessRule(me, activeLab, route.access)).map(
    ({ path, label, section }) => ({ path, label, section }),
  );
}

export function getDefaultRoute(
  me: MeResponse | null | undefined,
  activeLab: MeLab | null | undefined,
): string {
  if (!me) {
    return '/login';
  }
  if (me.kind === 'student') {
    return '/student';
  }
  if (hasLabPermission(activeLab, 'issue.hourly', ['full'])) {
    return '/desk';
  }
  if (hasLabPermission(activeLab, 'labs.manage', ['full'])) {
    return '/department';
  }
  if (me.isSuperAdmin) {
    return '/admin';
  }
  if (me.isAdmin && me.labs.length === 0) {
    return '/imports';
  }
  const firstNav = getNavigationItems(me, activeLab)[0];
  return firstNav ? firstNav.path : '/forbidden';
}

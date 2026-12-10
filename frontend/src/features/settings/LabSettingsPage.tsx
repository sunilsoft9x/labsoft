import { FormEvent, useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  listDepartments,
  listDepartmentLabs,
  listLabStaff,
  listStaffUsers,
  removeLabStaff,
  setInchargeAbsence,
  transferStock,
  updateLabSettings,
  upsertLabStaff,
  writeOffShelfStock,
} from '../../api/governance';
import { getLabSettings, listItems } from '../../api/inventory';
import {
  ApiError,
  LabRole,
  LabStaffMember,
  OverrideEffect,
  PermissionOverride,
} from '../../api/types';
import { ME_QUERY_KEY, useAuth } from '../../auth/AuthContext';
import { getApprovalCapability, hasLabPermission } from '../../auth/permissions';
import { formatIstDateTime } from '../../lib/time';

const WEEKDAYS = [
  { day: 1, label: 'Mon' },
  { day: 2, label: 'Tue' },
  { day: 3, label: 'Wed' },
  { day: 4, label: 'Thu' },
  { day: 5, label: 'Fri' },
  { day: 6, label: 'Sat' },
  { day: 7, label: 'Sun' },
];

const GRANTABLE_BY_ROLE: Record<LabRole, string[]> = {
  LabIncharge: [],
  LabInstructor: ['items.edit', 'cost.view', 'reports.export'],
  LabAttendant: ['items.edit', 'po.receive'],
};

const DENIABLE_BY_ROLE: Record<LabRole, string[]> = {
  LabIncharge: [],
  LabInstructor: ['issue.hourly', 'issue.days.request', 'return.process', 'incident.report', 'po.request', 'po.receive', 'audit.stocktake', 'holds.manage'],
  LabAttendant: ['issue.hourly', 'return.process', 'incident.report', 'audit.stocktake'],
};

function getErr(err: unknown, fallback: string): string {
  if (err instanceof ApiError) return err.message;
  if (err instanceof Error) return err.message;
  return fallback;
}

function toTimeInput(value: string): string {
  return value.slice(0, 5);
}

function toTimeApi(value: string): string {
  return value.length === 5 ? `${value}:00` : value;
}

export function LabSettingsPage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();
  const labId = activeLab?.id ?? '';

  const [banner, setBanner] = useState<{ kind: 'success' | 'error'; message: string } | null>(null);

  // Settings form
  const [hourlyDefaultMin, setHourlyDefaultMin] = useState('120');
  const [hourlyMaxExtensionMin, setHourlyMaxExtensionMin] = useState('60');
  const [daysDefault, setDaysDefault] = useState('7');
  const [daysMax, setDaysMax] = useState('60');
  const [openTime, setOpenTime] = useState('09:00');
  const [closeTime, setCloseTime] = useState('17:00');
  const [workingDays, setWorkingDays] = useState<number[]>([1, 2, 3, 4, 5, 6]);

  // Staff assignment / override form
  const [selectedUserId, setSelectedUserId] = useState('');
  const [selectedRole, setSelectedRole] = useState<LabRole>('LabInstructor');
  const [overridesMap, setOverridesMap] = useState<Record<string, OverrideEffect>>({});

  // Absence form
  const [absenceUserId, setAbsenceUserId] = useState('');
  const [absenceUntilLocal, setAbsenceUntilLocal] = useState('');

  // Shelf write-off & transfer forms
  const [transferItemId, setTransferItemId] = useState('');
  const [transferTargetLabId, setTransferTargetLabId] = useState('');
  const [transferQty, setTransferQty] = useState('1');
  const [transferReason, setTransferReason] = useState('');

  const [writeoffItemId, setWriteoffItemId] = useState('');
  const [writeoffQty, setWriteoffQty] = useState('1');
  const [writeoffReason, setWriteoffReason] = useState('');

  const canEditSettings = Boolean(me?.isSuperAdmin || hasLabPermission(activeLab, 'settings.edit', ['full']));
  const canManageStaff = Boolean(me?.isSuperAdmin || hasLabPermission(activeLab, 'staff.manage', ['full']));
  const canManageIncharge = Boolean(me?.isSuperAdmin || hasLabPermission(activeLab, 'labs.manage', ['full']));
  const canTransfer = Boolean(me?.isSuperAdmin || hasLabPermission(activeLab, 'transfer.approve', ['full']));
  const writeoffCap = getApprovalCapability(me, activeLab, 'incident.approve');

  const settingsQuery = useQuery({
    queryKey: ['lab-settings', labId],
    queryFn: () => getLabSettings(labId),
    enabled: Boolean(labId),
  });

  const labStaffQuery = useQuery({
    queryKey: ['lab-staff', labId],
    queryFn: () => listLabStaff(labId),
    enabled: Boolean(labId),
  });

  const allStaffQuery = useQuery({
    queryKey: ['all-staff'],
    queryFn: listStaffUsers,
    enabled: canManageStaff,
  });

  const itemsQuery = useQuery({
    queryKey: ['lab-items', labId, 'settings'],
    queryFn: () => listItems(labId),
    enabled: Boolean(labId) && (canTransfer || writeoffCap.allowed),
  });

  const deptsQuery = useQuery({
    queryKey: ['departments', 'active'],
    queryFn: () => listDepartments(false),
    enabled: canTransfer,
  });

  const deptLabsQuery = useQuery({
    queryKey: ['department-labs', activeLab?.departmentId ?? '', 'active'],
    queryFn: () => listDepartmentLabs(activeLab!.departmentId, false),
    enabled: Boolean(activeLab?.departmentId) && canTransfer,
  });

  useEffect(() => {
    const s = settingsQuery.data;
    if (!s) return;
    setHourlyDefaultMin(String(s.hourlyDefaultMin));
    setHourlyMaxExtensionMin(String(s.hourlyMaxExtensionMin));
    setDaysDefault(String(s.daysDefault));
    setDaysMax(String(s.daysMax));
    setOpenTime(toTimeInput(s.openTime));
    setCloseTime(toTimeInput(s.closeTime));
    setWorkingDays(s.workingDays);
  }, [settingsQuery.data]);

  const settingsMutation = useMutation({
    mutationFn: () =>
      updateLabSettings(labId, {
        hourlyDefaultMin: Number(hourlyDefaultMin),
        hourlyMaxExtensionMin: Number(hourlyMaxExtensionMin),
        daysDefault: Number(daysDefault),
        daysMax: Number(daysMax),
        openTime: toTimeApi(openTime),
        closeTime: toTimeApi(closeTime),
        workingDays,
      }),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Lab settings saved.' });
      await queryClient.invalidateQueries({ queryKey: ['lab-settings', labId] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to save settings.') }),
  });

  const saveStaffMutation = useMutation({
    mutationFn: () => {
      const overrides: PermissionOverride[] = Object.entries(overridesMap).map(([permission, effect]) => ({
        permission,
        effect,
      }));
      return upsertLabStaff(labId, selectedUserId, { role: selectedRole, overrides });
    },
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Staff role and overrides updated.' });
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['lab-staff', labId] }),
        queryClient.invalidateQueries({ queryKey: ['all-staff'] }),
      ]);
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to update staff overrides.') }),
  });

  const removeStaffMutation = useMutation({
    mutationFn: (userId: string) => removeLabStaff(labId, userId),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Staff member removed from lab.' });
      await queryClient.invalidateQueries({ queryKey: ['lab-staff', labId] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to remove staff.') }),
  });

  const absenceMutation = useMutation({
    mutationFn: (args: { userId: string; until: string | null }) =>
      setInchargeAbsence(labId, args.userId, args.until),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Incharge availability updated.' });
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['lab-staff', labId] }),
        queryClient.invalidateQueries({ queryKey: ME_QUERY_KEY }),
      ]);
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to update absence.') }),
  });

  const transferMutation = useMutation({
    mutationFn: () =>
      transferStock({
        fromItemId: transferItemId,
        toLabId: transferTargetLabId,
        qty: Number(transferQty),
        reason: transferReason.trim(),
      }),
    onSuccess: async () => {
      setTransferReason('');
      setBanner({ kind: 'success', message: 'Inter-lab transfer completed.' });
      await queryClient.invalidateQueries({ queryKey: ['lab-items', labId] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Transfer failed.') }),
  });

  const writeoffMutation = useMutation({
    mutationFn: () =>
      writeOffShelfStock(labId, writeoffItemId, {
        qty: Number(writeoffQty),
        reason: writeoffReason.trim(),
      }),
    onSuccess: async () => {
      setWriteoffReason('');
      setBanner({ kind: 'success', message: 'Shelf write-off recorded.' });
      await queryClient.invalidateQueries({ queryKey: ['lab-items', labId] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Shelf write-off failed.') }),
  });

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Lab Settings</h1>
        <p className="mt-2 text-sm text-slate-600">Select an active laboratory to manage settings.</p>
      </section>
    );
  }

  const labStaff: LabStaffMember[] = labStaffQuery.data ?? [];
  const allStaff = allStaffQuery.data ?? [];
  const incharges = labStaff.filter((s) => s.role === 'LabIncharge');

  const selectMemberForEdit = (member: LabStaffMember) => {
    setSelectedUserId(member.userId);
    setSelectedRole(member.role as LabRole);
    const map: Record<string, OverrideEffect> = {};
    for (const ov of member.overrides) {
      map[ov.permission] = ov.effect;
    }
    setOverridesMap(map);
  };

  const handleSettingsSubmit = (e: FormEvent) => {
    e.preventDefault();
    settingsMutation.mutate();
  };

  const handleStaffSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (!selectedUserId) return;
    saveStaffMutation.mutate();
  };

  return (
    <section className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Lab Settings & Staff</h1>
        <p className="text-sm text-slate-600">
          Loan defaults, working hours, staff roles, permission overrides, and availability for {activeLab.name}.
        </p>
      </div>

      {banner && (
        <div
          role={banner.kind === 'error' ? 'alert' : 'status'}
          className={`rounded-xl border p-4 text-sm ${
            banner.kind === 'error'
              ? 'border-red-200 bg-red-50 text-red-800'
              : 'border-emerald-200 bg-emerald-50 text-emerald-800'
          }`}
        >
          {banner.message}
        </div>
      )}

      {/* Loan Defaults & Hours */}
      <form onSubmit={handleSettingsSubmit} className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <h2 className="text-lg font-semibold text-slate-900">Loan Defaults & Working Hours</h2>

        <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
          <label className="text-xs">
            <span className="font-medium text-slate-600">Hourly Default (minutes)</span>
            <input
              type="number"
              min={15}
              max={720}
              disabled={!canEditSettings}
              value={hourlyDefaultMin}
              onChange={(e) => setHourlyDefaultMin(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
            />
          </label>
          <label className="text-xs">
            <span className="font-medium text-slate-600">Hourly Max Extension (minutes)</span>
            <input
              type="number"
              min={0}
              max={480}
              disabled={!canEditSettings}
              value={hourlyMaxExtensionMin}
              onChange={(e) => setHourlyMaxExtensionMin(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
            />
          </label>
          <label className="text-xs">
            <span className="font-medium text-slate-600">Days Default</span>
            <input
              type="number"
              min={1}
              max={180}
              disabled={!canEditSettings}
              value={daysDefault}
              onChange={(e) => setDaysDefault(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
            />
          </label>
          <label className="text-xs">
            <span className="font-medium text-slate-600">Days Max</span>
            <input
              type="number"
              min={1}
              max={180}
              disabled={!canEditSettings}
              value={daysMax}
              onChange={(e) => setDaysMax(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
            />
          </label>
          <label className="text-xs">
            <span className="font-medium text-slate-600">Open Time (IST)</span>
            <input
              type="time"
              disabled={!canEditSettings}
              value={openTime}
              onChange={(e) => setOpenTime(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
            />
          </label>
          <label className="text-xs">
            <span className="font-medium text-slate-600">Close Time (IST)</span>
            <input
              type="time"
              disabled={!canEditSettings}
              value={closeTime}
              onChange={(e) => setCloseTime(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
            />
          </label>
        </div>

        <div className="space-y-1">
          <span className="text-xs font-medium text-slate-600">Working Days</span>
          <div className="flex flex-wrap gap-3">
            {WEEKDAYS.map((w) => (
              <label key={w.day} className="inline-flex items-center gap-1.5 text-sm">
                <input
                  type="checkbox"
                  disabled={!canEditSettings}
                  checked={workingDays.includes(w.day)}
                  onChange={(e) =>
                    setWorkingDays((prev) =>
                      e.target.checked
                        ? [...prev, w.day].sort((a, b) => a - b)
                        : prev.filter((d) => d !== w.day),
                    )
                  }
                />
                {w.label}
              </label>
            ))}
          </div>
        </div>

        {canEditSettings && (
          <div className="flex justify-end">
            <button
              type="submit"
              disabled={settingsMutation.isPending}
              className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              {settingsMutation.isPending ? 'Saving...' : 'Save Settings'}
            </button>
          </div>
        )}
      </form>

      {/* Lab Staff & Permission Overrides */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <h2 className="text-lg font-semibold text-slate-900">Lab Staff & Permission Overrides</h2>

        <div className="overflow-x-auto">
          <table className="w-full text-sm text-left">
            <thead className="bg-slate-50 text-xs uppercase text-slate-500">
              <tr>
                <th className="py-2 px-3">Staff Member</th>
                <th className="py-2 px-3">Role</th>
                <th className="py-2 px-3">Overrides</th>
                <th className="py-2 px-3">Absence</th>
                {canManageStaff && <th className="py-2 px-3">Actions</th>}
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {labStaff.map((member) => {
                const isSelf = member.userId === me?.id;
                return (
                  <tr key={member.userId} data-testid={`lab-staff-${member.email}`}>
                    <td className="py-2 px-3">
                      <div className="font-medium text-slate-900">{member.fullName}</div>
                      <div className="text-xs text-slate-500">{member.email}</div>
                    </td>
                    <td className="py-2 px-3">{member.role}</td>
                    <td className="py-2 px-3 text-xs">
                      {member.overrides.length === 0
                        ? 'Default'
                        : member.overrides.map((o) => `${o.effect}:${o.permission}`).join(', ')}
                    </td>
                    <td className="py-2 px-3 text-xs">
                      {member.absentUntil ? `Until ${formatIstDateTime(member.absentUntil)}` : 'Available'}
                    </td>
                    {canManageStaff && (
                      <td className="py-2 px-3 space-x-2">
                        <button
                          type="button"
                          disabled={isSelf || (member.role === 'LabIncharge' && !canManageIncharge)}
                          onClick={() => selectMemberForEdit(member)}
                          className="text-xs font-medium text-indigo-600 hover:text-indigo-700 disabled:opacity-40 cursor-pointer"
                        >
                          Edit
                        </button>
                        <button
                          type="button"
                          disabled={isSelf || (member.role === 'LabIncharge' && !canManageIncharge)}
                          onClick={() => removeStaffMutation.mutate(member.userId)}
                          className="text-xs font-medium text-rose-600 hover:text-rose-700 disabled:opacity-40 cursor-pointer"
                        >
                          Remove
                        </button>
                      </td>
                    )}
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>

        {canManageStaff && (
          <form onSubmit={handleStaffSubmit} className="rounded-lg bg-slate-50 border border-slate-200 p-4 space-y-3">
            <div className="text-sm font-medium text-slate-800">Assign or Update Lab Staff Overrides</div>
            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
              <label className="text-xs">
                <span className="text-slate-600">Staff User</span>
                <select
                  aria-label="Select staff user"
                  value={selectedUserId}
                  onChange={(e) => {
                    const uid = e.target.value;
                    setSelectedUserId(uid);
                    const existing = labStaff.find((s) => s.userId === uid);
                    if (existing) {
                      selectMemberForEdit(existing);
                    } else {
                      setSelectedRole('LabInstructor');
                      setOverridesMap({});
                    }
                  }}
                  className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                >
                  <option value="">Choose staff user...</option>
                  {allStaff
                    .filter((s) => s.id !== me?.id && s.isActive)
                    .map((s) => (
                      <option key={s.id} value={s.id}>
                        {s.fullName} ({s.email})
                      </option>
                    ))}
                </select>
              </label>

              <label className="text-xs">
                <span className="text-slate-600">Role</span>
                <select
                  aria-label="Lab role"
                  value={selectedRole}
                  onChange={(e) => {
                    setSelectedRole(e.target.value as LabRole);
                    setOverridesMap({});
                  }}
                  className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                >
                  <option value="LabAttendant">LabAttendant</option>
                  <option value="LabInstructor">LabInstructor</option>
                  {canManageIncharge && <option value="LabIncharge">LabIncharge</option>}
                </select>
              </label>
            </div>

            {GRANTABLE_BY_ROLE[selectedRole].length > 0 && (
              <div className="space-y-1">
                <span className="text-xs font-medium text-slate-600">Grantable Permissions</span>
                <div className="flex flex-wrap gap-3">
                  {GRANTABLE_BY_ROLE[selectedRole].map((perm) => (
                    <label key={perm} className="inline-flex items-center gap-1.5 text-xs">
                      <input
                        type="checkbox"
                        aria-label={`Grant ${perm}`}
                        checked={overridesMap[perm] === 'grant'}
                        onChange={(e) =>
                          setOverridesMap((prev) => {
                            const next = { ...prev };
                            if (e.target.checked) next[perm] = 'grant';
                            else delete next[perm];
                            return next;
                          })
                        }
                      />
                      <span className="font-mono">{perm}</span>
                    </label>
                  ))}
                </div>
              </div>
            )}

            {DENIABLE_BY_ROLE[selectedRole].length > 0 && (
              <div className="space-y-1">
                <span className="text-xs font-medium text-slate-600">Deny Default Permissions</span>
                <div className="flex flex-wrap gap-3">
                  {DENIABLE_BY_ROLE[selectedRole].map((perm) => (
                    <label key={perm} className="inline-flex items-center gap-1.5 text-xs">
                      <input
                        type="checkbox"
                        aria-label={`Deny ${perm}`}
                        checked={overridesMap[perm] === 'deny'}
                        onChange={(e) =>
                          setOverridesMap((prev) => {
                            const next = { ...prev };
                            if (e.target.checked) next[perm] = 'deny';
                            else delete next[perm];
                            return next;
                          })
                        }
                      />
                      <span className="font-mono">{perm}</span>
                    </label>
                  ))}
                </div>
              </div>
            )}

            <button
              type="submit"
              disabled={!selectedUserId || saveStaffMutation.isPending}
              className="rounded-lg bg-indigo-600 px-4 py-1.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              Save Staff Assignment
            </button>
          </form>
        )}
      </div>

      {/* Incharge Absence */}
      {incharges.length > 0 && (
        <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
          <h2 className="text-lg font-semibold text-slate-900">Incharge Absence & Fallback</h2>
          <p className="text-xs text-slate-500">
            When no Lab Incharge is available, the Department Head can perform fallback approvals.
          </p>
          <div className="flex flex-wrap items-end gap-3">
            <label className="text-xs">
              <span className="text-slate-600">Incharge</span>
              <select
                aria-label="Incharge for absence"
                value={absenceUserId || incharges[0]?.userId || ''}
                onChange={(e) => setAbsenceUserId(e.target.value)}
                className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
              >
                {incharges.map((inc) => (
                  <option key={inc.userId} value={inc.userId}>
                    {inc.fullName}
                  </option>
                ))}
              </select>
            </label>

            <label className="text-xs">
              <span className="text-slate-600">Absent Until (local)</span>
              <input
                type="datetime-local"
                aria-label="Absent until"
                value={absenceUntilLocal}
                onChange={(e) => setAbsenceUntilLocal(e.target.value)}
                className="mt-1 rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
              />
            </label>

            <button
              type="button"
              disabled={!absenceUntilLocal || absenceMutation.isPending}
              onClick={() =>
                absenceMutation.mutate({
                  userId: absenceUserId || incharges[0].userId,
                  until: new Date(absenceUntilLocal).toISOString(),
                })
              }
              className="rounded-lg bg-amber-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-amber-700 disabled:opacity-50 cursor-pointer"
            >
              Mark Absent
            </button>

            <button
              type="button"
              disabled={absenceMutation.isPending}
              onClick={() =>
                absenceMutation.mutate({
                  userId: absenceUserId || incharges[0].userId,
                  until: null,
                })
              }
              className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm text-slate-700 hover:bg-slate-50 cursor-pointer"
            >
              Clear Absence
            </button>
          </div>
        </div>
      )}

      {/* Shelf Stock Operations (Transfer & Shelf Write-Off) */}
      {(canTransfer || writeoffCap.allowed) && (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
          {canTransfer && (
            <form
              onSubmit={(e) => {
                e.preventDefault();
                transferMutation.mutate();
              }}
              className="rounded-xl bg-white border border-slate-200 p-5 space-y-3"
            >
              <h2 className="text-lg font-semibold text-slate-900">Inter-Lab Bulk Transfer</h2>
              <select
                aria-label="Transfer source item"
                value={transferItemId}
                onChange={(e) => setTransferItemId(e.target.value)}
                className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
              >
                <option value="">Select bulk item...</option>
                {(itemsQuery.data ?? [])
                  .filter((i) => i.tracking === 'Bulk')
                  .map((i) => (
                    <option key={i.id} value={i.id}>
                      {i.sku} — {i.name} (avail: {i.availableQty})
                    </option>
                  ))}
              </select>
              <select
                aria-label="Destination lab"
                value={transferTargetLabId}
                onChange={(e) => setTransferTargetLabId(e.target.value)}
                className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
              >
                <option value="">Select destination lab...</option>
                {(deptLabsQuery.data ?? [])
                  .filter((l) => l.id !== labId)
                  .map((l) => (
                    <option key={l.id} value={l.id}>
                      {l.name}
                    </option>
                  ))}
                {deptsQuery.data && deptsQuery.data.length === 0 ? null : null}
              </select>
              <div className="grid grid-cols-2 gap-2">
                <input
                  type="number"
                  step="any"
                  min="0.001"
                  aria-label="Transfer quantity"
                  value={transferQty}
                  onChange={(e) => setTransferQty(e.target.value)}
                  className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
                <input
                  type="text"
                  required
                  aria-label="Transfer reason"
                  placeholder="Reason"
                  value={transferReason}
                  onChange={(e) => setTransferReason(e.target.value)}
                  className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </div>
              <button
                type="submit"
                disabled={!transferItemId || !transferTargetLabId || transferMutation.isPending}
                className="rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white disabled:opacity-50 cursor-pointer"
              >
                Transfer Stock
              </button>
            </form>
          )}

          {writeoffCap.allowed && (
            <form
              onSubmit={(e) => {
                e.preventDefault();
                writeoffMutation.mutate();
              }}
              className="rounded-xl bg-white border border-slate-200 p-5 space-y-3"
            >
              <h2 className="text-lg font-semibold text-slate-900">Shelf Write-Off (Bulk)</h2>
              <select
                aria-label="Write-off item"
                value={writeoffItemId}
                onChange={(e) => setWriteoffItemId(e.target.value)}
                className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
              >
                <option value="">Select bulk item...</option>
                {(itemsQuery.data ?? [])
                  .filter((i) => i.tracking === 'Bulk')
                  .map((i) => (
                    <option key={i.id} value={i.id}>
                      {i.sku} — {i.name} (avail: {i.availableQty})
                    </option>
                  ))}
              </select>
              <div className="grid grid-cols-2 gap-2">
                <input
                  type="number"
                  step="any"
                  min="0.001"
                  aria-label="Write-off quantity"
                  value={writeoffQty}
                  onChange={(e) => setWriteoffQty(e.target.value)}
                  className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
                <input
                  type="text"
                  required
                  aria-label="Write-off reason"
                  placeholder="Mandatory reason"
                  value={writeoffReason}
                  onChange={(e) => setWriteoffReason(e.target.value)}
                  className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </div>
              <button
                type="submit"
                disabled={!writeoffItemId || writeoffMutation.isPending}
                className="rounded-lg bg-rose-600 px-3 py-1.5 text-sm font-medium text-white disabled:opacity-50 cursor-pointer"
              >
                Write Off Shelf Stock
              </button>
            </form>
          )}
        </div>
      )}
    </section>
  );
}

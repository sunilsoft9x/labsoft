import { FormEvent, useEffect, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  appointDepartmentHead,
  archiveDepartment,
  archiveLab,
  createCourse,
  createDepartment,
  createLab,
  createStaffUser,
  deactivateCourse,
  deleteLabCourseMapping,
  getBackupDestinationStatuses,
  getStudentRegistryStatus,
  listDepartmentCourses,
  listDepartmentLabs,
  listDepartments,
  listStaffUsers,
  mergeLab,
  moveLabToDepartment,
  putLabCourseMapping,
  removeDepartmentHead,
  updateCourse,
  updateDepartment,
  updateLab,
  updateStaffUser,
} from '../../api/governance';
import { listLabCourses } from '../../api/inventory';
import { ApiError, Course, Department, Lab, LabMergeResult, StaffUser } from '../../api/types';
import { ME_QUERY_KEY, useAuth } from '../../auth/AuthContext';
import { hasLabPermission } from '../../auth/permissions';
import { formatIstDateTime } from '../../lib/time';

type AdminTab = 'departments' | 'labs' | 'courses' | 'staff' | 'status';

function getErr(err: unknown, fallback: string): string {
  if (err instanceof ApiError) return err.message;
  if (err instanceof Error) return err.message;
  return fallback;
}

export function AdminPage() {
  const { me } = useAuth();
  const queryClient = useQueryClient();

  const isSuperAdmin = Boolean(me?.isSuperAdmin);
  const managedDeptIds = useMemo(() => {
    if (!me) return new Set<string>();
    return new Set(
      me.labs
        .filter((lab) => hasLabPermission(lab, 'labs.manage', ['full']))
        .map((lab) => lab.departmentId),
    );
  }, [me]);

  const [tab, setTab] = useState<AdminTab>(isSuperAdmin ? 'departments' : 'labs');
  const [banner, setBanner] = useState<{ kind: 'success' | 'error'; message: string } | null>(null);

  // Departments state
  const [editingDeptId, setEditingDeptId] = useState<string | null>(null);
  const [deptCode, setDeptCode] = useState('');
  const [deptName, setDeptName] = useState('');
  const [deptHodEmail, setDeptHodEmail] = useState('');
  const [deptEscalation, setDeptEscalation] = useState('');
  const [appointDeptId, setAppointDeptId] = useState('');
  const [appointUserId, setAppointUserId] = useState('');

  // Labs & Lifecycle state
  const [selectedDeptId, setSelectedDeptId] = useState('');
  const [includeArchivedLabs, setIncludeArchivedLabs] = useState(false);
  const [editingLabId, setEditingLabId] = useState<string | null>(null);
  const [labCode, setLabCode] = useState('');
  const [labShortCode, setLabShortCode] = useState('');
  const [labName, setLabName] = useState('');
  const [labLocation, setLabLocation] = useState('');
  const [labDescription, setLabDescription] = useState('');

  const [lifecycleLabId, setLifecycleLabId] = useState('');
  const [moveTargetDeptId, setMoveTargetDeptId] = useState('');
  const [archiveDisposal, setArchiveDisposal] = useState<'empty' | 'transfer' | 'writeoff'>('empty');
  const [archiveTargetLabId, setArchiveTargetLabId] = useState('');
  const [archiveReason, setArchiveReason] = useState('');
  const [mergeTargetLabId, setMergeTargetLabId] = useState('');
  const [mergeResult, setMergeResult] = useState<LabMergeResult | null>(null);

  // Courses & Mappings state
  const [editingCourseId, setEditingCourseId] = useState<string | null>(null);
  const [courseCode, setCourseCode] = useState('');
  const [courseName, setCourseName] = useState('');
  const [courseVertical, setCourseVertical] = useState('');
  const [mappingLabId, setMappingLabId] = useState('');
  const [mappingCourseId, setMappingCourseId] = useState('');
  const [mappingPrimary, setMappingPrimary] = useState(false);

  // Staff provisioning state
  const [staffEmail, setStaffEmail] = useState('');
  const [staffFullName, setStaffFullName] = useState('');
  const [staffIsSuperAdmin, setStaffIsSuperAdmin] = useState(false);
  const [staffIsAdmin, setStaffIsAdmin] = useState(false);

  const departmentsQuery = useQuery({
    queryKey: ['departments', 'admin'],
    queryFn: () => listDepartments(true),
  });

  const visibleDepartments = useMemo(() => {
    const all = departmentsQuery.data ?? [];
    if (isSuperAdmin) return all;
    return all.filter((d) => managedDeptIds.has(d.id));
  }, [departmentsQuery.data, isSuperAdmin, managedDeptIds]);

  useEffect(() => {
    if (!selectedDeptId && visibleDepartments.length > 0) {
      setSelectedDeptId(visibleDepartments[0].id);
    }
  }, [selectedDeptId, visibleDepartments]);

  const deptLabsQuery = useQuery({
    queryKey: ['department-labs', selectedDeptId, includeArchivedLabs],
    queryFn: () => listDepartmentLabs(selectedDeptId, includeArchivedLabs),
    enabled: Boolean(selectedDeptId),
  });

  const deptCoursesQuery = useQuery({
    queryKey: ['department-courses', selectedDeptId],
    queryFn: () => listDepartmentCourses(selectedDeptId),
    enabled: Boolean(selectedDeptId),
  });

  const allCoursesForMappingQuery = useQuery({
    queryKey: ['all-courses-mapping', (departmentsQuery.data ?? []).map((d) => d.id)],
    queryFn: async () => {
      const depts = (departmentsQuery.data ?? []).filter((d) => d.status === 'Active');
      const lists = await Promise.all(depts.map((d) => listDepartmentCourses(d.id)));
      return lists.flat().filter((c) => c.isActive);
    },
    enabled: tab === 'courses' && Boolean(departmentsQuery.data?.length),
  });

  const labMappingsQuery = useQuery({
    queryKey: ['lab-courses', mappingLabId],
    queryFn: () => listLabCourses(mappingLabId),
    enabled: tab === 'courses' && Boolean(mappingLabId),
  });

  const staffQuery = useQuery({
    queryKey: ['all-staff'],
    queryFn: listStaffUsers,
    enabled: isSuperAdmin,
  });

  const registryStatusQuery = useQuery({
    queryKey: ['admin-registry-status'],
    queryFn: getStudentRegistryStatus,
    enabled: tab === 'status',
  });

  const backupStatusQuery = useQuery({
    queryKey: ['admin-backup-status'],
    queryFn: getBackupDestinationStatuses,
    enabled: isSuperAdmin && tab === 'status',
  });

  const invalidateOrg = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['departments'] }),
      queryClient.invalidateQueries({ queryKey: ['department-labs'] }),
      queryClient.invalidateQueries({ queryKey: ['department-courses'] }),
      queryClient.invalidateQueries({ queryKey: ['lab-courses'] }),
      queryClient.invalidateQueries({ queryKey: ['all-staff'] }),
      queryClient.invalidateQueries({ queryKey: ME_QUERY_KEY }),
    ]);
  };

  // --- Mutations ---

  const saveDeptMutation = useMutation({
    mutationFn: () => {
      const payload = {
        code: deptCode.trim(),
        name: deptName.trim(),
        hodEmail: deptHodEmail.trim() || null,
        writeoffEscalationValue: deptEscalation.trim() ? Number(deptEscalation) : null,
      };
      return editingDeptId ? updateDepartment(editingDeptId, payload) : createDepartment(payload);
    },
    onSuccess: async (dept) => {
      setEditingDeptId(null);
      setDeptCode('');
      setDeptName('');
      setDeptHodEmail('');
      setDeptEscalation('');
      setSelectedDeptId(dept.id);
      setBanner({ kind: 'success', message: `Department ${dept.name} saved.` });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to save department.') }),
  });

  const archiveDeptMutation = useMutation({
    mutationFn: (id: string) => archiveDepartment(id),
    onSuccess: async (dept) => {
      setBanner({ kind: 'success', message: `Department ${dept.name} archived.` });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Cannot archive department.') }),
  });

  const appointHeadMutation = useMutation({
    mutationFn: (args: { deptId: string; userId: string; remove?: boolean }) =>
      args.remove ? removeDepartmentHead(args.deptId, args.userId) : appointDepartmentHead(args.deptId, args.userId),
    onSuccess: async (_, args) => {
      setBanner({
        kind: 'success',
        message: args.remove ? 'Department Head removed.' : 'Department Head appointed.',
      });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to update Department Head.') }),
  });

  const saveLabMutation = useMutation({
    mutationFn: () => {
      const payload = {
        code: labCode.trim(),
        shortCode: labShortCode.trim(),
        name: labName.trim(),
        location: labLocation.trim(),
        description: labDescription.trim() || null,
      };
      return editingLabId
        ? updateLab(selectedDeptId, editingLabId, payload)
        : createLab(selectedDeptId, payload);
    },
    onSuccess: async (lab) => {
      setEditingLabId(null);
      setLabCode('');
      setLabShortCode('');
      setLabName('');
      setLabLocation('');
      setLabDescription('');
      setBanner({ kind: 'success', message: `Laboratory ${lab.name} saved.` });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to save lab.') }),
  });

  const moveLabMutation = useMutation({
    mutationFn: () => moveLabToDepartment(lifecycleLabId, moveTargetDeptId),
    onSuccess: async (lab) => {
      setBanner({ kind: 'success', message: `Moved ${lab.name} to target department.` });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Move lab failed.') }),
  });

  const archiveLabMutation = useMutation({
    mutationFn: () =>
      archiveLab(
        lifecycleLabId,
        archiveDisposal === 'empty'
          ? undefined
          : {
              disposal: archiveDisposal,
              targetLabId: archiveDisposal === 'transfer' ? archiveTargetLabId || null : null,
              reason: archiveReason.trim() || null,
            },
      ),
    onSuccess: async (lab) => {
      setArchiveReason('');
      setBanner({ kind: 'success', message: `Archived ${lab.name}.` });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Archive lab failed.') }),
  });

  const mergeLabMutation = useMutation({
    mutationFn: () => mergeLab(lifecycleLabId, mergeTargetLabId),
    onSuccess: async (res) => {
      setMergeResult(res);
      setBanner({ kind: 'success', message: 'Lab merged and source archived.' });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Merge lab failed.') }),
  });

  const saveCourseMutation = useMutation({
    mutationFn: () => {
      const payload = {
        courseCode: courseCode.trim(),
        courseName: courseName.trim(),
        vertical: courseVertical.trim(),
      };
      return editingCourseId
        ? updateCourse(selectedDeptId, editingCourseId, payload)
        : createCourse(selectedDeptId, payload);
    },
    onSuccess: async (course) => {
      setEditingCourseId(null);
      setCourseCode('');
      setCourseName('');
      setCourseVertical('');
      setBanner({ kind: 'success', message: `Course ${course.courseCode} saved.` });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to save course.') }),
  });

  const deactivateCourseMutation = useMutation({
    mutationFn: (courseId: string) => deactivateCourse(selectedDeptId, courseId),
    onSuccess: async (course) => {
      setBanner({ kind: 'success', message: `Course ${course.courseCode} deactivated.` });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to deactivate course.') }),
  });

  const putMappingMutation = useMutation({
    mutationFn: () => putLabCourseMapping(mappingLabId, mappingCourseId, mappingPrimary),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Course mapped to lab.' });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to map course.') }),
  });

  const deleteMappingMutation = useMutation({
    mutationFn: (courseId: string) => deleteLabCourseMapping(mappingLabId, courseId),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Course mapping removed.' });
      await invalidateOrg();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to remove mapping.') }),
  });

  const createStaffMutation = useMutation({
    mutationFn: () =>
      createStaffUser({
        email: staffEmail.trim(),
        fullName: staffFullName.trim(),
        isSuperAdmin: staffIsSuperAdmin,
        isAdmin: staffIsAdmin,
      }),
    onSuccess: async (user) => {
      setStaffEmail('');
      setStaffFullName('');
      setStaffIsSuperAdmin(false);
      setStaffIsAdmin(false);
      setBanner({ kind: 'success', message: `Provisioned staff user ${user.email}.` });
      await queryClient.invalidateQueries({ queryKey: ['all-staff'] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to provision staff user.') }),
  });

  const updateStaffMutation = useMutation({
    mutationFn: (args: { user: StaffUser; isActive: boolean; isSuperAdmin: boolean; isAdmin?: boolean }) =>
      updateStaffUser(args.user.id, {
        fullName: args.user.fullName,
        isActive: args.isActive,
        isSuperAdmin: args.isSuperAdmin,
        isAdmin: args.isAdmin ?? Boolean(args.user.isAdmin),
      }),
    onSuccess: async (user) => {
      setBanner({ kind: 'success', message: `Updated ${user.email}.` });
      await queryClient.invalidateQueries({ queryKey: ['all-staff'] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to update staff user.') }),
  });

  const allDepartments: Department[] = departmentsQuery.data ?? [];
  const deptLabs: Lab[] = deptLabsQuery.data ?? [];
  const activeDeptLabs = deptLabs.filter((l) => l.status === 'Active');
  const deptCourses: Course[] = deptCoursesQuery.data ?? [];
  const staffUsers: StaffUser[] = staffQuery.data ?? [];

  const availableTabs: Array<{ id: AdminTab; label: string }> = isSuperAdmin
    ? [
        { id: 'departments', label: 'Departments' },
        { id: 'labs', label: 'Labs & Lifecycle' },
        { id: 'courses', label: 'Courses & Mappings' },
        { id: 'staff', label: 'Staff Provisioning' },
        { id: 'status', label: 'Registry & Backup Status' },
      ]
    : [
        { id: 'labs', label: 'Labs & Lifecycle' },
        { id: 'courses', label: 'Courses & Mappings' },
        { id: 'status', label: 'Registry & Backup Status' },
      ];

  return (
    <section className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Administration</h1>
        <p className="text-sm text-slate-600">
          Manage organizational hierarchy, courses, staff provisioning, and system status.
        </p>
      </div>

      {/* Tabs */}
      <div className="flex flex-wrap gap-2 border-b border-slate-200 pb-3">
        {availableTabs.map((item) => (
          <button
            key={item.id}
            type="button"
            onClick={() => setTab(item.id)}
            className={`rounded-lg px-3 py-1.5 text-sm font-medium cursor-pointer ${
              tab === item.id
                ? 'bg-indigo-600 text-white'
                : 'bg-white border border-slate-300 text-slate-700 hover:bg-slate-50'
            }`}
          >
            {item.label}
          </button>
        ))}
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

      {/* Departments Tab (SuperAdmin only) */}
      {tab === 'departments' && isSuperAdmin && (
        <div className="space-y-6">
          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              saveDeptMutation.mutate();
            }}
            className="rounded-xl bg-white border border-slate-200 p-5 space-y-4"
          >
            <h2 className="text-lg font-semibold text-slate-900">
              {editingDeptId ? 'Edit Department' : 'Create Department'}
            </h2>
            <div className="grid grid-cols-1 sm:grid-cols-4 gap-3">
              <label className="text-xs">
                <span className="text-slate-600">Code</span>
                <input
                  type="text"
                  required
                  aria-label="Department code"
                  value={deptCode}
                  onChange={(e) => setDeptCode(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs">
                <span className="text-slate-600">Name</span>
                <input
                  type="text"
                  required
                  aria-label="Department name"
                  value={deptName}
                  onChange={(e) => setDeptName(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs">
                <span className="text-slate-600">HOD Email (@chitkara.edu.in)</span>
                <input
                  type="email"
                  aria-label="HOD email"
                  value={deptHodEmail}
                  onChange={(e) => setDeptHodEmail(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs">
                <span className="text-slate-600">Write-off Escalation (INR)</span>
                <input
                  type="number"
                  min="0"
                  step="any"
                  aria-label="Escalation value"
                  value={deptEscalation}
                  onChange={(e) => setDeptEscalation(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
            </div>
            <div className="flex gap-2">
              <button
                type="submit"
                disabled={saveDeptMutation.isPending}
                className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 cursor-pointer"
              >
                {editingDeptId ? 'Update Department' : 'Create Department'}
              </button>
              {editingDeptId && (
                <button
                  type="button"
                  onClick={() => {
                    setEditingDeptId(null);
                    setDeptCode('');
                    setDeptName('');
                    setDeptHodEmail('');
                    setDeptEscalation('');
                  }}
                  className="rounded-lg border border-slate-300 px-4 py-2 text-sm text-slate-700 cursor-pointer"
                >
                  Cancel
                </button>
              )}
            </div>
          </form>

          <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
            <h2 className="text-lg font-semibold text-slate-900">Departments</h2>
            <div className="overflow-x-auto">
              <table className="w-full text-sm text-left">
                <thead className="bg-slate-50 text-xs uppercase text-slate-500">
                  <tr>
                    <th className="py-2 px-3">Code</th>
                    <th className="py-2 px-3">Name</th>
                    <th className="py-2 px-3">Status</th>
                    <th className="py-2 px-3">Department Heads</th>
                    <th className="py-2 px-3">Actions</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {allDepartments.map((dept) => {
                    const heads = staffUsers.filter((u) =>
                      u.departmentRoles.some((r) => r.departmentId === dept.id),
                    );
                    return (
                      <tr key={dept.id} data-testid={`dept-row-${dept.code}`}>
                        <td className="py-2 px-3 font-mono text-xs">{dept.code}</td>
                        <td className="py-2 px-3 font-medium text-slate-900">{dept.name}</td>
                        <td className="py-2 px-3">{dept.status}</td>
                        <td className="py-2 px-3 text-xs">
                          {heads.length === 0
                            ? 'None'
                            : heads.map((h) => (
                                <span key={h.id} className="inline-flex items-center gap-1 mr-2 bg-slate-100 px-2 py-0.5 rounded">
                                  {h.fullName}
                                  <button
                                    type="button"
                                    onClick={() =>
                                      appointHeadMutation.mutate({
                                        deptId: dept.id,
                                        userId: h.id,
                                        remove: true,
                                      })
                                    }
                                    className="text-rose-600 font-bold cursor-pointer"
                                    title={`Remove ${h.fullName}`}
                                  >
                                    ×
                                  </button>
                                </span>
                              ))}
                        </td>
                        <td className="py-2 px-3 space-x-2">
                          <button
                            type="button"
                            onClick={() => {
                              setEditingDeptId(dept.id);
                              setDeptCode(dept.code);
                              setDeptName(dept.name);
                              setDeptHodEmail(dept.hodEmail ?? '');
                              setDeptEscalation(
                                dept.writeoffEscalationValue !== null
                                  ? String(dept.writeoffEscalationValue)
                                  : '',
                              );
                            }}
                            className="text-xs font-medium text-indigo-600 cursor-pointer"
                          >
                            Edit
                          </button>
                          {dept.status === 'Active' && (
                            <button
                              type="button"
                              onClick={() => archiveDeptMutation.mutate(dept.id)}
                              className="text-xs font-medium text-rose-600 cursor-pointer"
                            >
                              Archive
                            </button>
                          )}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>

            <div className="rounded-lg bg-slate-50 border border-slate-200 p-4 flex flex-wrap items-end gap-3">
              <label className="text-xs">
                <span className="text-slate-600 block">Department</span>
                <select
                  aria-label="Appoint head department"
                  value={appointDeptId}
                  onChange={(e) => setAppointDeptId(e.target.value)}
                  className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                >
                  <option value="">Choose department...</option>
                  {allDepartments
                    .filter((d) => d.status === 'Active')
                    .map((d) => (
                      <option key={d.id} value={d.id}>
                        {d.name}
                      </option>
                    ))}
                </select>
              </label>

              <label className="text-xs">
                <span className="text-slate-600 block">Staff User</span>
                <select
                  aria-label="Appoint head staff"
                  value={appointUserId}
                  onChange={(e) => setAppointUserId(e.target.value)}
                  className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                >
                  <option value="">Choose staff...</option>
                  {staffUsers
                    .filter((u) => u.isActive)
                    .map((u) => (
                      <option key={u.id} value={u.id}>
                        {u.fullName} ({u.email})
                      </option>
                    ))}
                </select>
              </label>

              <button
                type="button"
                disabled={!appointDeptId || !appointUserId || appointHeadMutation.isPending}
                onClick={() =>
                  appointHeadMutation.mutate({ deptId: appointDeptId, userId: appointUserId })
                }
                className="rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white disabled:opacity-50 cursor-pointer"
              >
                Appoint Department Head
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Labs & Lifecycle Tab */}
      {tab === 'labs' && (
        <div className="space-y-6">
          <div className="rounded-xl bg-white border border-slate-200 p-4 flex flex-wrap items-center justify-between gap-4">
            <label className="text-sm flex items-center gap-2">
              <span className="font-medium text-slate-600">Department:</span>
              <select
                aria-label="Managed department for labs"
                value={selectedDeptId}
                onChange={(e) => {
                  setSelectedDeptId(e.target.value);
                  setEditingLabId(null);
                  setLifecycleLabId('');
                }}
                className="rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
              >
                {visibleDepartments.map((d) => (
                  <option key={d.id} value={d.id}>
                    {d.name}
                  </option>
                ))}
              </select>
            </label>

            <label className="inline-flex items-center gap-2 text-sm">
              <input
                type="checkbox"
                checked={includeArchivedLabs}
                onChange={(e) => setIncludeArchivedLabs(e.target.checked)}
              />
              Include archived labs
            </label>
          </div>

          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              saveLabMutation.mutate();
            }}
            className="rounded-xl bg-white border border-slate-200 p-5 space-y-4"
          >
            <h2 className="text-lg font-semibold text-slate-900">
              {editingLabId ? 'Edit Laboratory' : 'Create Laboratory'}
            </h2>
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
              <label className="text-xs">
                <span className="text-slate-600">Lab Code</span>
                <input
                  type="text"
                  required
                  aria-label="Lab code"
                  value={labCode}
                  onChange={(e) => setLabCode(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs">
                <span className="text-slate-600">Short Code</span>
                <input
                  type="text"
                  required
                  aria-label="Lab short code"
                  value={labShortCode}
                  onChange={(e) => setLabShortCode(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs">
                <span className="text-slate-600">Lab Name</span>
                <input
                  type="text"
                  required
                  aria-label="Lab name"
                  value={labName}
                  onChange={(e) => setLabName(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs">
                <span className="text-slate-600">Location</span>
                <input
                  type="text"
                  required
                  aria-label="Lab location"
                  value={labLocation}
                  onChange={(e) => setLabLocation(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs sm:col-span-2">
                <span className="text-slate-600">Description</span>
                <input
                  type="text"
                  aria-label="Lab description"
                  value={labDescription}
                  onChange={(e) => setLabDescription(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
            </div>
            <button
              type="submit"
              disabled={!selectedDeptId || saveLabMutation.isPending}
              className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              {editingLabId ? 'Update Laboratory' : 'Create Laboratory'}
            </button>
          </form>

          <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
            <h2 className="text-lg font-semibold text-slate-900">Laboratories</h2>
            <div className="overflow-x-auto">
              <table className="w-full text-sm text-left">
                <thead className="bg-slate-50 text-xs uppercase text-slate-500">
                  <tr>
                    <th className="py-2 px-3">Code</th>
                    <th className="py-2 px-3">Short</th>
                    <th className="py-2 px-3">Name</th>
                    <th className="py-2 px-3">Location</th>
                    <th className="py-2 px-3">Status</th>
                    <th className="py-2 px-3">Actions</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {deptLabs.map((lab) => (
                    <tr key={lab.id} data-testid={`lab-row-${lab.code}`}>
                      <td className="py-2 px-3 font-mono text-xs">{lab.code}</td>
                      <td className="py-2 px-3 font-mono text-xs">{lab.shortCode}</td>
                      <td className="py-2 px-3 font-medium text-slate-900">{lab.name}</td>
                      <td className="py-2 px-3">{lab.location}</td>
                      <td className="py-2 px-3">{lab.status}</td>
                      <td className="py-2 px-3 space-x-2">
                        {lab.status === 'Active' && (
                          <>
                            <button
                              type="button"
                              onClick={() => {
                                setEditingLabId(lab.id);
                                setLabCode(lab.code);
                                setLabShortCode(lab.shortCode);
                                setLabName(lab.name);
                                setLabLocation(lab.location);
                                setLabDescription(lab.description ?? '');
                              }}
                              className="text-xs font-medium text-indigo-600 cursor-pointer"
                            >
                              Edit
                            </button>
                            <button
                              type="button"
                              onClick={() => setLifecycleLabId(lab.id)}
                              className="text-xs font-medium text-amber-700 cursor-pointer"
                            >
                              Lifecycle
                            </button>
                          </>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            {lifecycleLabId && (
              <div className="rounded-lg bg-slate-50 border border-slate-200 p-4 space-y-4">
                <h3 className="text-sm font-semibold text-slate-900">
                  Lifecycle Operations for {deptLabs.find((l) => l.id === lifecycleLabId)?.name}
                </h3>

                {isSuperAdmin && (
                  <div className="flex flex-wrap items-end gap-2">
                    <label className="text-xs">
                      <span className="text-slate-600 block">Move to Department</span>
                      <select
                        aria-label="Move target department"
                        value={moveTargetDeptId}
                        onChange={(e) => setMoveTargetDeptId(e.target.value)}
                        className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                      >
                        <option value="">Select department...</option>
                        {allDepartments
                          .filter((d) => d.status === 'Active' && d.id !== selectedDeptId)
                          .map((d) => (
                            <option key={d.id} value={d.id}>
                              {d.name}
                            </option>
                          ))}
                      </select>
                    </label>
                    <button
                      type="button"
                      disabled={!moveTargetDeptId || moveLabMutation.isPending}
                      onClick={() => moveLabMutation.mutate()}
                      className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium cursor-pointer"
                    >
                      Move Lab
                    </button>
                  </div>
                )}

                <div className="flex flex-wrap items-end gap-2">
                  <label className="text-xs">
                    <span className="text-slate-600 block">Archive Disposal</span>
                    <select
                      aria-label="Archive disposal"
                      value={archiveDisposal}
                      onChange={(e) => setArchiveDisposal(e.target.value as 'empty' | 'transfer' | 'writeoff')}
                      className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                    >
                      <option value="empty">Empty lab (no stock)</option>
                      <option value="transfer">Transfer remaining stock</option>
                      <option value="writeoff">Write off remaining stock</option>
                    </select>
                  </label>
                  {archiveDisposal === 'transfer' && (
                    <select
                      aria-label="Archive transfer target lab"
                      value={archiveTargetLabId}
                      onChange={(e) => setArchiveTargetLabId(e.target.value)}
                      className="rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                    >
                      <option value="">Target lab...</option>
                      {activeDeptLabs
                        .filter((l) => l.id !== lifecycleLabId)
                        .map((l) => (
                          <option key={l.id} value={l.id}>
                            {l.name}
                          </option>
                        ))}
                    </select>
                  )}
                  {archiveDisposal !== 'empty' && (
                    <input
                      type="text"
                      placeholder="Disposal reason"
                      value={archiveReason}
                      onChange={(e) => setArchiveReason(e.target.value)}
                      className="rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                    />
                  )}
                  <button
                    type="button"
                    disabled={archiveLabMutation.isPending}
                    onClick={() => archiveLabMutation.mutate()}
                    className="rounded-lg bg-rose-600 px-3 py-1.5 text-sm font-medium text-white cursor-pointer"
                  >
                    Archive Lab
                  </button>
                </div>

                <div className="flex flex-wrap items-end gap-2">
                  <label className="text-xs">
                    <span className="text-slate-600 block">Merge Into Lab</span>
                    <select
                      aria-label="Merge target lab"
                      value={mergeTargetLabId}
                      onChange={(e) => setMergeTargetLabId(e.target.value)}
                      className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                    >
                      <option value="">Target lab...</option>
                      {activeDeptLabs
                        .filter((l) => l.id !== lifecycleLabId)
                        .map((l) => (
                          <option key={l.id} value={l.id}>
                            {l.name}
                          </option>
                        ))}
                    </select>
                  </label>
                  <button
                    type="button"
                    disabled={!mergeTargetLabId || mergeLabMutation.isPending}
                    onClick={() => mergeLabMutation.mutate()}
                    className="rounded-lg bg-amber-600 px-3 py-1.5 text-sm font-medium text-white cursor-pointer"
                  >
                    Merge Lab
                  </button>
                </div>

                {mergeResult && mergeResult.relocations.length > 0 && (
                  <div className="text-xs text-slate-700 bg-white p-3 rounded border border-slate-200">
                    Relocations needed: {mergeResult.relocations.map((r) => `${r.sku} (${r.qty})`).join(', ')}
                  </div>
                )}
              </div>
            )}
          </div>
        </div>
      )}

      {/* Courses & Mappings Tab */}
      {tab === 'courses' && (
        <div className="space-y-6">
          <div className="rounded-xl bg-white border border-slate-200 p-4">
            <label className="text-sm flex items-center gap-2">
              <span className="font-medium text-slate-600">Department:</span>
              <select
                aria-label="Managed department for courses"
                value={selectedDeptId}
                onChange={(e) => {
                  setSelectedDeptId(e.target.value);
                  setMappingLabId('');
                }}
                className="rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
              >
                {visibleDepartments.map((d) => (
                  <option key={d.id} value={d.id}>
                    {d.name}
                  </option>
                ))}
              </select>
            </label>
          </div>

          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              saveCourseMutation.mutate();
            }}
            className="rounded-xl bg-white border border-slate-200 p-5 space-y-4"
          >
            <h2 className="text-lg font-semibold text-slate-900">
              {editingCourseId ? 'Edit Course' : 'Create Course'}
            </h2>
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
              <input
                type="text"
                required
                aria-label="Course code"
                placeholder="Course code (e.g. CSE-301)"
                value={courseCode}
                onChange={(e) => setCourseCode(e.target.value)}
                className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
              />
              <input
                type="text"
                required
                aria-label="Course name"
                placeholder="Course name"
                value={courseName}
                onChange={(e) => setCourseName(e.target.value)}
                className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
              />
              <input
                type="text"
                required
                aria-label="Course vertical"
                placeholder="Vertical (e.g. Embedded)"
                value={courseVertical}
                onChange={(e) => setCourseVertical(e.target.value)}
                className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
              />
            </div>
            <button
              type="submit"
              disabled={!selectedDeptId || saveCourseMutation.isPending}
              className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white cursor-pointer"
            >
              {editingCourseId ? 'Update Course' : 'Create Course'}
            </button>
          </form>

          <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
            <h2 className="text-lg font-semibold text-slate-900">Department Courses</h2>
            <ul className="divide-y divide-slate-100 text-sm">
              {deptCourses.map((c) => (
                <li key={c.id} className="py-2 flex items-center justify-between gap-4">
                  <div>
                    <span className="font-mono text-xs mr-2">{c.courseCode}</span>
                    <span className="font-medium text-slate-900">{c.courseName}</span>
                    <span className="text-xs text-slate-500 ml-2">({c.vertical})</span>
                    {!c.isActive && (
                      <span className="ml-2 text-xs text-rose-600 font-medium">Inactive</span>
                    )}
                  </div>
                  <div className="space-x-2">
                    <button
                      type="button"
                      onClick={() => {
                        setEditingCourseId(c.id);
                        setCourseCode(c.courseCode);
                        setCourseName(c.courseName);
                        setCourseVertical(c.vertical);
                      }}
                      className="text-xs font-medium text-indigo-600 cursor-pointer"
                    >
                      Edit
                    </button>
                    {c.isActive && (
                      <button
                        type="button"
                        onClick={() => deactivateCourseMutation.mutate(c.id)}
                        className="text-xs font-medium text-rose-600 cursor-pointer"
                      >
                        Deactivate
                      </button>
                    )}
                  </div>
                </li>
              ))}
            </ul>
          </div>

          <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
            <h2 className="text-lg font-semibold text-slate-900">Lab Course Mappings</h2>
            <div className="flex flex-wrap items-end gap-3">
              <label className="text-xs">
                <span className="text-slate-600 block">Laboratory</span>
                <select
                  aria-label="Lab for course mapping"
                  value={mappingLabId}
                  onChange={(e) => setMappingLabId(e.target.value)}
                  className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                >
                  <option value="">Choose lab...</option>
                  {activeDeptLabs.map((l) => (
                    <option key={l.id} value={l.id}>
                      {l.name}
                    </option>
                  ))}
                </select>
              </label>

              <label className="text-xs">
                <span className="text-slate-600 block">Course</span>
                <select
                  aria-label="Course to map"
                  value={mappingCourseId}
                  onChange={(e) => setMappingCourseId(e.target.value)}
                  className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                >
                  <option value="">Choose course...</option>
                  {(allCoursesForMappingQuery.data ?? deptCourses.filter((c) => c.isActive)).map((c) => (
                    <option key={c.id} value={c.id}>
                      {c.courseCode} — {c.courseName}
                    </option>
                  ))}
                </select>
              </label>

              <label className="inline-flex items-center gap-1.5 text-sm py-1.5">
                <input
                  type="checkbox"
                  checked={mappingPrimary}
                  onChange={(e) => setMappingPrimary(e.target.checked)}
                />
                Primary
              </label>

              <button
                type="button"
                disabled={!mappingLabId || !mappingCourseId || putMappingMutation.isPending}
                onClick={() => putMappingMutation.mutate()}
                className="rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white disabled:opacity-50 cursor-pointer"
              >
                Map Course
              </button>
            </div>

            {mappingLabId && (
              <ul className="divide-y divide-slate-100 text-sm">
                {(labMappingsQuery.data ?? []).map((m) => (
                  <li key={m.courseId} className="py-2 flex items-center justify-between">
                    <span>
                      <span className="font-mono text-xs mr-2">{m.courseCode}</span>
                      {m.courseName}
                      {m.isPrimary && (
                        <span className="ml-2 rounded bg-indigo-50 px-2 py-0.5 text-xs text-indigo-700">
                          Primary
                        </span>
                      )}
                    </span>
                    <button
                      type="button"
                      onClick={() => deleteMappingMutation.mutate(m.courseId)}
                      className="text-xs text-rose-600 cursor-pointer"
                    >
                      Remove
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </div>
        </div>
      )}

      {/* Staff Provisioning Tab (SuperAdmin only) */}
      {tab === 'staff' && isSuperAdmin && (
        <div className="space-y-6">
          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              createStaffMutation.mutate();
            }}
            className="rounded-xl bg-white border border-slate-200 p-5 space-y-4"
          >
            <h2 className="text-lg font-semibold text-slate-900">Provision Staff Account</h2>
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-3 items-end">
              <label className="text-xs">
                <span className="text-slate-600">Chitkara Email</span>
                <input
                  type="email"
                  required
                  aria-label="Staff email"
                  placeholder="name@chitkara.edu.in"
                  value={staffEmail}
                  onChange={(e) => setStaffEmail(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="text-xs">
                <span className="text-slate-600">Full Name</span>
                <input
                  type="text"
                  required
                  aria-label="Staff full name"
                  value={staffFullName}
                  onChange={(e) => setStaffFullName(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
              <label className="inline-flex items-center gap-2 text-sm py-2">
                <input
                  type="checkbox"
                  checked={staffIsSuperAdmin}
                  onChange={(e) => setStaffIsSuperAdmin(e.target.checked)}
                />
                SuperAdmin
              </label>
              <label className="inline-flex items-center gap-2 text-sm py-2" title="May import staff and students by CSV; no other SuperAdmin power">
                <input
                  type="checkbox"
                  checked={staffIsAdmin}
                  onChange={(e) => setStaffIsAdmin(e.target.checked)}
                />
                Admin (CSV imports)
              </label>
            </div>
            <button
              type="submit"
              disabled={createStaffMutation.isPending}
              className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white cursor-pointer"
            >
              Provision Staff
            </button>
          </form>

          <div className="rounded-xl bg-white border border-slate-200 p-5">
            <h2 className="text-lg font-semibold text-slate-900 mb-3">Staff Directory</h2>
            <div className="overflow-x-auto">
              <table className="w-full text-sm text-left">
                <thead className="bg-slate-50 text-xs uppercase text-slate-500">
                  <tr>
                    <th className="py-2 px-3">Name</th>
                    <th className="py-2 px-3">Email</th>
                    <th className="py-2 px-3">Roles</th>
                    <th className="py-2 px-3">Status</th>
                    <th className="py-2 px-3">Actions</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {staffUsers.map((u) => (
                    <tr key={u.id}>
                      <td className="py-2 px-3 font-medium">{u.fullName}</td>
                      <td className="py-2 px-3 text-xs">{u.email}</td>
                      <td className="py-2 px-3 text-xs">
                        {u.isSuperAdmin && (
                          <span className="mr-1 rounded bg-indigo-100 px-2 py-0.5 text-indigo-800">
                            SuperAdmin
                          </span>
                        )}
                        {u.isAdmin && (
                          <span className="mr-1 rounded bg-emerald-100 px-2 py-0.5 text-emerald-800">Admin</span>
                        )}
                        {u.departmentRoles.map((d) => `${d.departmentName}: ${d.role}`).join(', ')}
                        {u.labRoles.length > 0 ? ` (${u.labRoles.length} lab role(s))` : ''}
                      </td>
                      <td className="py-2 px-3">{u.isActive ? 'Active' : 'Inactive'}</td>
                      <td className="py-2 px-3 space-x-2">
                        <button
                          type="button"
                          onClick={() =>
                            updateStaffMutation.mutate({
                              user: u,
                              isActive: !u.isActive,
                              isSuperAdmin: u.isSuperAdmin,
                            })
                          }
                          className="text-xs text-indigo-600 cursor-pointer"
                        >
                          {u.isActive ? 'Deactivate' : 'Activate'}
                        </button>
                        <button
                          type="button"
                          onClick={() =>
                            updateStaffMutation.mutate({
                              user: u,
                              isActive: u.isActive,
                              isSuperAdmin: !u.isSuperAdmin,
                            })
                          }
                          className="text-xs text-slate-700 cursor-pointer"
                        >
                          {u.isSuperAdmin ? 'Demote' : 'Make SuperAdmin'}
                        </button>
                        <button
                          type="button"
                          onClick={() =>
                            updateStaffMutation.mutate({
                              user: u,
                              isActive: u.isActive,
                              isSuperAdmin: u.isSuperAdmin,
                              isAdmin: !u.isAdmin,
                            })
                          }
                          className="text-xs text-emerald-700 cursor-pointer"
                        >
                          {u.isAdmin ? 'Remove Admin' : 'Make Admin'}
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      )}

      {/* Registry & Backup Status Tab */}
      {tab === 'status' && (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
          <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
            <h2 className="text-lg font-semibold text-slate-900">Student Registry Import Status</h2>
            {registryStatusQuery.data ? (
              <dl className="grid grid-cols-2 gap-3 text-sm">
                <div className="rounded-lg bg-slate-50 p-3">
                  <dt className="text-xs text-slate-500">Active Students</dt>
                  <dd className="text-xl font-semibold text-slate-900">
                    {registryStatusQuery.data.activeStudents}
                  </dd>
                </div>
                <div className="rounded-lg bg-slate-50 p-3">
                  <dt className="text-xs text-slate-500">Inactive Students</dt>
                  <dd className="text-xl font-semibold text-slate-900">
                    {registryStatusQuery.data.inactiveStudents}
                  </dd>
                </div>
                <div className="col-span-2 rounded-lg bg-slate-50 p-3">
                  <dt className="text-xs text-slate-500">Last Synced</dt>
                  <dd className="text-sm font-medium text-slate-900">
                    {registryStatusQuery.data.lastSyncedAt
                      ? formatIstDateTime(registryStatusQuery.data.lastSyncedAt)
                      : 'Never synced. Use CSV Import to upload the registry.'}
                  </dd>
                </div>
              </dl>
            ) : (
              <p className="text-sm text-slate-500">Loading registry status...</p>
            )}
          </div>

          {isSuperAdmin ? (
            <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
              <h2 className="text-lg font-semibold text-slate-900">Backup Status per Destination</h2>
              <p className="text-xs text-slate-500">
                Encrypted off-host backups report each upload result to LabSoft.
              </p>
              {backupStatusQuery.isLoading ? (
                <p className="text-sm text-slate-500">Loading backup status...</p>
              ) : backupStatusQuery.isError ? (
                <p className="text-sm text-red-700" role="alert">
                  Could not load backup status: {getErr(backupStatusQuery.error, 'Request failed.')}
                </p>
              ) : backupStatusQuery.data?.length ? (
                <ul className="divide-y divide-slate-100 text-sm">
                  {backupStatusQuery.data.map((status) => (
                    <li key={status.destination} className="py-2.5">
                      <div className="flex items-center justify-between gap-3">
                        <span className="font-medium text-slate-800">{status.destination}</span>
                        <span className={`rounded-full px-2.5 py-0.5 text-xs ${
                          status.lastAttemptOk
                            ? 'bg-green-100 text-green-800'
                            : 'bg-red-100 text-red-800'
                        }`}>
                          {status.lastAttemptOk ? 'Last upload verified' : 'Last upload failed'}
                        </span>
                      </div>
                      <p className="mt-1 text-xs text-slate-500">
                          Last attempt: {formatIstDateTime(status.lastAttemptAt)}
                        </p>
                        <p className="mt-1 text-xs text-slate-500">
                        Last success: {formatIstDateTime(status.lastSuccessAt)}
                        {status.lastSuccessFileName ? ` · ${status.lastSuccessFileName}` : ''}
                      </p>
                      {status.lastAttemptError && (
                        <p className="mt-1 text-xs text-red-700">{status.lastAttemptError}</p>
                      )}
                    </li>
                  ))}
                </ul>
              ) : (
                <p className="text-sm text-slate-500">Awaiting first backup report.</p>
              )}
            </div>
          ) : (
            <div className="rounded-xl bg-white border border-slate-200 p-5">
              <h2 className="text-lg font-semibold text-slate-900">Backup Status</h2>
              <p className="mt-2 text-sm text-slate-500">Backup status is available to SuperAdmins only.</p>
            </div>
          )}
        </div>
      )}
    </section>
  );
}

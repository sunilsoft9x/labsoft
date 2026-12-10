import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  approveIssueRequest,
  approvePurchaseOrder,
  decideIncident,
  listDepartmentLabs,
  listDepartments,
  listLabIncidents,
  listLabIssueRequests,
  listLabStaff,
  listPurchaseOrders,
  previewReport,
  rejectIssueRequest,
  setInchargeAbsence,
} from '../../api/governance';
import {
  ApiError,
  DaysIssueRequest,
  Lab,
  LabIncident,
  LabStaffMember,
  PurchaseOrder,
} from '../../api/types';
import { ME_QUERY_KEY, useAuth } from '../../auth/AuthContext';
import { hasLabPermission } from '../../auth/permissions';
import { formatApiQuantity } from '../../lib/decimal';
import { formatIstDateTime } from '../../lib/time';

function getErr(err: unknown, fallback: string): string {
  if (err instanceof ApiError) return err.message;
  if (err instanceof Error) return err.message;
  return fallback;
}

interface PendingLabQueue {
  lab: Lab;
  daysRequests: DaysIssueRequest[];
  incidents: LabIncident[];
  purchaseOrders: PurchaseOrder[];
}

export function DepartmentDashboardPage() {
  const { me } = useAuth();
  const queryClient = useQueryClient();

  const managedDeptIds = useMemo(() => {
    if (!me) return new Set<string>();
    return new Set(
      me.labs
        .filter((lab) => hasLabPermission(lab, 'labs.manage', ['full']))
        .map((lab) => lab.departmentId),
    );
  }, [me]);

  const [selectedDeptId, setSelectedDeptId] = useState('');
  const [banner, setBanner] = useState<{ kind: 'success' | 'error'; message: string } | null>(null);

  const departmentsQuery = useQuery({
    queryKey: ['departments', 'dept-dashboard'],
    queryFn: () => listDepartments(false),
  });

  const visibleDepartments = useMemo(() => {
    const all = departmentsQuery.data ?? [];
    if (me?.isSuperAdmin) return all;
    return all.filter((d) => managedDeptIds.has(d.id));
  }, [departmentsQuery.data, me?.isSuperAdmin, managedDeptIds]);

  useEffect(() => {
    if (!selectedDeptId && visibleDepartments.length > 0) {
      setSelectedDeptId(visibleDepartments[0].id);
    }
  }, [selectedDeptId, visibleDepartments]);

  const labsQuery = useQuery({
    queryKey: ['department-labs', selectedDeptId, 'active'],
    queryFn: () => listDepartmentLabs(selectedDeptId, false),
    enabled: Boolean(selectedDeptId),
  });

  const stockAlertsQuery = useQuery({
    queryKey: ['dept-stock-alerts', selectedDeptId],
    queryFn: () => previewReport('stock-register', { departmentId: selectedDeptId }),
    enabled: Boolean(selectedDeptId),
  });

  const defaultersQuery = useQuery({
    queryKey: ['dept-defaulters', selectedDeptId],
    queryFn: () => previewReport('defaulters', { departmentId: selectedDeptId }),
    enabled: Boolean(selectedDeptId),
  });

  const deptLabs: Lab[] = labsQuery.data ?? [];
  const meLabById = useMemo(
    () => new Map((me?.labs ?? []).map((lab) => [lab.id, lab])),
    [me?.labs],
  );

  const fallbackLabs = useMemo(
    () =>
      deptLabs.filter((lab) => {
        const meLab = meLabById.get(lab.id);
        return meLab && !meLab.inchargeAvailable;
      }),
    [deptLabs, meLabById],
  );

  const fallbackQueuesQuery = useQuery({
    queryKey: ['dept-fallback-queues', selectedDeptId, fallbackLabs.map((l) => l.id)],
    queryFn: async (): Promise<PendingLabQueue[]> => {
      return Promise.all(
        fallbackLabs.map(async (lab) => {
          const [daysRequests, incidents, purchaseOrders] = await Promise.all([
            listLabIssueRequests(lab.id, 'Requested'),
            listLabIncidents(lab.id, 'Reported'),
            listPurchaseOrders(lab.id, 'Requested'),
          ]);
          return { lab, daysRequests, incidents, purchaseOrders };
        }),
      );
    },
    enabled: fallbackLabs.length > 0,
  });

  const inchargesByLabQuery = useQuery({
    queryKey: ['dept-lab-incharges', selectedDeptId, deptLabs.map((l) => l.id)],
    queryFn: async () => {
      const entries = await Promise.all(
        deptLabs.map(async (lab) => [lab.id, await listLabStaff(lab.id)] as const),
      );
      return Object.fromEntries(entries) as Record<string, LabStaffMember[]>;
    },
    enabled: deptLabs.length > 0,
  });

  const refreshAll = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['dept-fallback-queues', selectedDeptId] }),
      queryClient.invalidateQueries({ queryKey: ['dept-stock-alerts', selectedDeptId] }),
      queryClient.invalidateQueries({ queryKey: ['dept-defaulters', selectedDeptId] }),
      queryClient.invalidateQueries({ queryKey: ['dept-lab-incharges', selectedDeptId] }),
      queryClient.invalidateQueries({ queryKey: ME_QUERY_KEY }),
    ]);
  };

  const fallbackDaysMutation = useMutation({
    mutationFn: (args: { id: string; approve: boolean }) =>
      args.approve ? approveIssueRequest(args.id) : rejectIssueRequest(args.id),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Fallback Days request decision recorded.' });
      await refreshAll();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Fallback action failed.') }),
  });

  const fallbackIncidentMutation = useMutation({
    mutationFn: (args: { id: string; decision: 'WriteOff' | 'Recovered' | 'Reject' }) =>
      decideIncident(args.id, { decision: args.decision, notes: 'Department Head fallback' }),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Fallback incident decision recorded.' });
      await refreshAll();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Fallback incident failed.') }),
  });

  const fallbackPoMutation = useMutation({
    mutationFn: (id: string) => approvePurchaseOrder(id),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Fallback PO approval recorded.' });
      await refreshAll();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Fallback PO approval failed.') }),
  });

  const toggleAbsenceMutation = useMutation({
    mutationFn: (args: { labId: string; userId: string; markAbsent: boolean }) =>
      setInchargeAbsence(
        args.labId,
        args.userId,
        args.markAbsent ? new Date(Date.now() + 24 * 60 * 60 * 1000).toISOString() : null,
      ),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Incharge availability updated.' });
      await refreshAll();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to update absence.') }),
  });

  const lowStockRows = (stockAlertsQuery.data?.rows ?? []).filter((row) => row.status === 'Low');
  const overdueRows = (defaultersQuery.data?.rows ?? []).filter((row) => row.issueId);
  const fallbackQueues = fallbackQueuesQuery.data ?? [];

  return (
    <section className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold text-slate-900">Department Dashboard</h1>
          <p className="text-sm text-slate-600">
            Cross-lab stock alerts, overdue loans, Incharge availability, and fallback approvals.
          </p>
        </div>

        <div className="flex items-center gap-3">
          {visibleDepartments.length > 0 && (
            <select
              aria-label="Department selector"
              value={selectedDeptId}
              onChange={(e) => setSelectedDeptId(e.target.value)}
              className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm"
            >
              {visibleDepartments.map((d) => (
                <option key={d.id} value={d.id}>
                  {d.name}
                </option>
              ))}
            </select>
          )}
          <Link
            to="/reports"
            className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50"
          >
            Open Reports
          </Link>
        </div>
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

      {/* Summary Cards */}
      <div className="grid grid-cols-1 sm:grid-cols-4 gap-4">
        <div className="rounded-xl bg-white border border-slate-200 p-4">
          <div className="text-xs text-slate-500">Active Labs</div>
          <div className="text-2xl font-semibold text-slate-900 mt-1">{deptLabs.length}</div>
        </div>
        <div className="rounded-xl bg-white border border-slate-200 p-4">
          <div className="text-xs text-slate-500">Low Stock Alerts</div>
          <div className="text-2xl font-semibold text-amber-700 mt-1">{lowStockRows.length}</div>
        </div>
        <div className="rounded-xl bg-white border border-slate-200 p-4">
          <div className="text-xs text-slate-500">Overdue Loans</div>
          <div className="text-2xl font-semibold text-rose-700 mt-1">{overdueRows.length}</div>
        </div>
        <div className="rounded-xl bg-white border border-slate-200 p-4">
          <div className="text-xs text-slate-500">Labs in Fallback Mode</div>
          <div className="text-2xl font-semibold text-indigo-700 mt-1">{fallbackLabs.length}</div>
        </div>
      </div>

      {/* Labs & Incharge Availability */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
        <h2 className="text-lg font-semibold text-slate-900">Department Laboratories</h2>
        <div className="overflow-x-auto">
          <table className="w-full text-sm text-left">
            <thead className="bg-slate-50 text-xs uppercase text-slate-500">
              <tr>
                <th className="py-2 px-3">Lab</th>
                <th className="py-2 px-3">Location</th>
                <th className="py-2 px-3">Incharge Status</th>
                <th className="py-2 px-3">Quick Absence</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {deptLabs.map((lab) => {
                const meLab = meLabById.get(lab.id);
                const available = meLab?.inchargeAvailable ?? true;
                const incharges = (inchargesByLabQuery.data?.[lab.id] ?? []).filter(
                  (s) => s.role === 'LabIncharge',
                );
                return (
                  <tr key={lab.id} data-testid={`dept-lab-${lab.code}`}>
                    <td className="py-2 px-3 font-medium text-slate-900">{lab.name}</td>
                    <td className="py-2 px-3 text-slate-600">{lab.location}</td>
                    <td className="py-2 px-3">
                      <span
                        className={`rounded-full px-2.5 py-0.5 text-xs font-medium ${
                          available
                            ? 'bg-emerald-100 text-emerald-800'
                            : 'bg-amber-100 text-amber-800'
                        }`}
                      >
                        {available ? 'Incharge Available' : 'Incharge Absent (Fallback)'}
                      </span>
                    </td>
                    <td className="py-2 px-3">
                      {incharges.map((inc) => (
                        <button
                          key={inc.userId}
                          type="button"
                          disabled={toggleAbsenceMutation.isPending}
                          onClick={() =>
                            toggleAbsenceMutation.mutate({
                              labId: lab.id,
                              userId: inc.userId,
                              markAbsent: !inc.absentUntil,
                            })
                          }
                          className="text-xs font-medium text-indigo-600 hover:text-indigo-700 mr-2 cursor-pointer"
                        >
                          {inc.absentUntil ? `Clear ${inc.fullName}` : `Mark ${inc.fullName} absent 24h`}
                        </button>
                      ))}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </div>

      {/* Pending Fallback Approvals */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <h2 className="text-lg font-semibold text-slate-900">Pending Fallback Approvals</h2>
        {fallbackLabs.length === 0 ? (
          <p className="text-sm text-slate-500">
            All labs currently have an available Incharge. Fallback approvals appear here when a lab&apos;s Incharge is absent.
          </p>
        ) : fallbackQueues.every(
            (q) =>
              q.daysRequests.length === 0 &&
              q.incidents.length === 0 &&
              q.purchaseOrders.length === 0,
          ) ? (
          <p className="text-sm text-slate-500">No pending items across labs with absent Incharges.</p>
        ) : (
          <div className="space-y-4">
            {fallbackQueues.map((q) => (
              <div key={q.lab.id} className="space-y-2">
                {q.daysRequests.map((req) => (
                  <div
                    key={req.id}
                    className="rounded-lg border border-amber-200 bg-amber-50/40 p-3 flex flex-wrap items-center justify-between gap-3"
                  >
                    <div className="text-sm">
                      <span className="font-semibold">{q.lab.name}</span> · Days Request{' '}
                      <span className="font-mono">ISS-{String(req.referenceNumber).padStart(6, '0')}</span> for{' '}
                      {req.studentFullName} ({req.durationDays}d)
                    </div>
                    <div className="flex gap-2">
                      <button
                        type="button"
                        disabled={fallbackDaysMutation.isPending}
                        onClick={() => fallbackDaysMutation.mutate({ id: req.id, approve: true })}
                        className="rounded-lg bg-amber-600 px-3 py-1 text-xs font-medium text-white cursor-pointer"
                      >
                        Approve (Fallback)
                      </button>
                      <button
                        type="button"
                        disabled={fallbackDaysMutation.isPending}
                        onClick={() => fallbackDaysMutation.mutate({ id: req.id, approve: false })}
                        className="rounded-lg border border-rose-300 bg-white px-3 py-1 text-xs font-medium text-rose-700 cursor-pointer"
                      >
                        Reject
                      </button>
                    </div>
                  </div>
                ))}

                {q.incidents.map((inc) => (
                  <div
                    key={inc.id}
                    className="rounded-lg border border-amber-200 bg-amber-50/40 p-3 flex flex-wrap items-center justify-between gap-3"
                  >
                    <div className="text-sm">
                      <span className="font-semibold">{q.lab.name}</span> · Incident ({inc.type}):{' '}
                      {inc.itemName} ({formatApiQuantity(inc.quantity)} {inc.unitCode})
                    </div>
                    <div className="flex gap-2">
                      <button
                        type="button"
                        disabled={fallbackIncidentMutation.isPending}
                        onClick={() =>
                          fallbackIncidentMutation.mutate({ id: inc.id, decision: 'WriteOff' })
                        }
                        className="rounded-lg bg-rose-600 px-3 py-1 text-xs font-medium text-white cursor-pointer"
                      >
                        Write off (Fallback)
                      </button>
                      <button
                        type="button"
                        disabled={fallbackIncidentMutation.isPending}
                        onClick={() =>
                          fallbackIncidentMutation.mutate({ id: inc.id, decision: 'Recovered' })
                        }
                        className="rounded-lg bg-emerald-600 px-3 py-1 text-xs font-medium text-white cursor-pointer"
                      >
                        Recovered
                      </button>
                    </div>
                  </div>
                ))}

                {q.purchaseOrders.map((po) => (
                  <div
                    key={po.id}
                    className="rounded-lg border border-amber-200 bg-amber-50/40 p-3 flex flex-wrap items-center justify-between gap-3"
                  >
                    <div className="text-sm">
                      <span className="font-semibold">{q.lab.name}</span> · PO {po.poNumber} ({po.vendorName})
                    </div>
                    <button
                      type="button"
                      disabled={fallbackPoMutation.isPending}
                      onClick={() => fallbackPoMutation.mutate(po.id)}
                      className="rounded-lg bg-amber-600 px-3 py-1 text-xs font-medium text-white cursor-pointer"
                    >
                      Approve PO (Fallback)
                    </button>
                  </div>
                ))}
              </div>
            ))}
          </div>
        )}
      </div>

      {/* Stock Alerts & Overdue Loans */}
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
          <h2 className="text-lg font-semibold text-slate-900">Stock Alerts</h2>
          {lowStockRows.length === 0 ? (
            <p className="text-sm text-slate-500">All department items are above minimum threshold.</p>
          ) : (
            <ul className="divide-y divide-slate-100 text-sm">
              {lowStockRows.map((row, idx) => (
                <li key={idx} className="py-2 flex justify-between gap-3">
                  <div>
                    <div className="font-medium text-slate-900">
                      {String(row.item)} <span className="font-mono text-xs text-slate-500">({String(row.sku)})</span>
                    </div>
                    <div className="text-xs text-slate-500">{String(row.lab)}</div>
                  </div>
                  <div className="text-right text-xs">
                    <span className="font-semibold text-amber-700">
                      {String(row.available)} {String(row.unit)}
                    </span>
                    <div className="text-slate-400">min {String(row.threshold)}</div>
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>

        <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
          <h2 className="text-lg font-semibold text-slate-900">Overdue Loans</h2>
          {overdueRows.length === 0 ? (
            <p className="text-sm text-slate-500">No overdue loans in this department.</p>
          ) : (
            <ul className="divide-y divide-slate-100 text-sm">
              {overdueRows.map((row, idx) => (
                <li key={idx} className="py-2 flex justify-between gap-3">
                  <div>
                    <div className="font-medium text-slate-900">
                      ISS-{String(row.reference).padStart(6, '0')} · {String(row.student)} ({String(row.roll)})
                    </div>
                    <div className="text-xs text-slate-500">
                      {String(row.lab)} · Due {formatIstDateTime(String(row.dueAt))}
                    </div>
                  </div>
                  <div className="text-right text-xs">
                    <span className="rounded bg-rose-100 px-2 py-0.5 text-rose-800 font-medium">
                      {String(row.escalation)}
                    </span>
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
    </section>
  );
}

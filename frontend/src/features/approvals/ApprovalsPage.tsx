import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  approveIssueRequest,
  approvePurchaseOrder,
  decideIncident,
  listLabIncidents,
  listLabIssueRequests,
  listPurchaseOrders,
  rejectIssueRequest,
} from '../../api/governance';
import { ApiError, DaysIssueRequest, LabIncident, PurchaseOrder } from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { getApprovalCapability } from '../../auth/permissions';
import { formatApiQuantity } from '../../lib/decimal';
import { formatIstDateTime } from '../../lib/time';

function formatIssueRef(referenceNumber: number): string {
  return `ISS-${String(referenceNumber).padStart(6, '0')}`;
}

function errorMessage(err: unknown, fallback: string): string {
  if (err instanceof ApiError) return err.message;
  if (err instanceof Error) return err.message;
  return fallback;
}

export function ApprovalsPage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();
  const labId = activeLab?.id ?? '';

  const [incidentNotes, setIncidentNotes] = useState<Record<string, string>>({});
  const [banner, setBanner] = useState<{ kind: 'success' | 'error'; message: string } | null>(null);

  const daysCap = getApprovalCapability(me, activeLab, 'issue.days.approve');
  const incidentCap = getApprovalCapability(me, activeLab, 'incident.approve');
  const poCap = getApprovalCapability(me, activeLab, 'po.approve');

  const daysQuery = useQuery({
    queryKey: ['lab-issue-requests', labId, 'Requested'],
    queryFn: () => listLabIssueRequests(labId, 'Requested'),
    enabled: Boolean(labId),
  });

  const incidentsQuery = useQuery({
    queryKey: ['lab-incidents', labId, 'Reported'],
    queryFn: () => listLabIncidents(labId, 'Reported'),
    enabled: Boolean(labId),
  });

  const posQuery = useQuery({
    queryKey: ['lab-purchase-orders', labId, 'Requested'],
    queryFn: () => listPurchaseOrders(labId, 'Requested'),
    enabled: Boolean(labId),
  });

  const invalidateAll = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['lab-issue-requests', labId] }),
      queryClient.invalidateQueries({ queryKey: ['lab-incidents', labId] }),
      queryClient.invalidateQueries({ queryKey: ['lab-purchase-orders', labId] }),
      queryClient.invalidateQueries({ queryKey: ['lab-items', labId] }),
    ]);
  };

  const daysMutation = useMutation({
    mutationFn: (args: { id: string; approve: boolean }) =>
      args.approve ? approveIssueRequest(args.id) : rejectIssueRequest(args.id),
    onSuccess: async (_, args) => {
      setBanner({
        kind: 'success',
        message: args.approve ? 'Days loan request approved.' : 'Days loan request rejected.',
      });
      await invalidateAll();
    },
    onError: (err) => setBanner({ kind: 'error', message: errorMessage(err, 'Action failed.') }),
  });

  const incidentMutation = useMutation({
    mutationFn: (args: { id: string; decision: 'WriteOff' | 'Recovered' | 'Reject'; notes: string | null }) =>
      decideIncident(args.id, { decision: args.decision, notes: args.notes }),
    onSuccess: async (res) => {
      setBanner({ kind: 'success', message: `Incident updated to ${res.status}.` });
      await invalidateAll();
    },
    onError: (err) => setBanner({ kind: 'error', message: errorMessage(err, 'Incident decision failed.') }),
  });

  const poMutation = useMutation({
    mutationFn: (id: string) => approvePurchaseOrder(id),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Purchase order approved.' });
      await invalidateAll();
    },
    onError: (err) => setBanner({ kind: 'error', message: errorMessage(err, 'PO approval failed.') }),
  });

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Approvals Queue</h1>
        <p className="mt-2 text-sm text-slate-600">Select an active laboratory to view pending approvals.</p>
      </section>
    );
  }

  const daysRequests: DaysIssueRequest[] = daysQuery.data ?? [];
  const incidents: LabIncident[] = incidentsQuery.data ?? [];
  const purchaseOrders: PurchaseOrder[] = posQuery.data ?? [];
  const totalPending = daysRequests.length + incidents.length + purchaseOrders.length;
  const isFallbackBanner = daysCap.isFallback || incidentCap.isFallback || poCap.isFallback;
  const waitingFallback =
    daysCap.waitingForAbsence || incidentCap.waitingForAbsence || poCap.waitingForAbsence;

  return (
    <section className="space-y-6">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold text-slate-900">Approvals Queue</h1>
          <p className="text-sm text-slate-600">
            Days loan requests, reported incidents, and purchase order approvals for {activeLab.name}.
          </p>
        </div>
        <div className="flex items-center gap-2">
          <span className="rounded-full bg-slate-100 px-3 py-1 text-xs font-medium text-slate-700">
            {totalPending} pending
          </span>
          {isFallbackBanner && (
            <span className="rounded-full bg-amber-100 px-3 py-1 text-xs font-semibold text-amber-800">
              Fallback approval active (Incharge absent)
            </span>
          )}
        </div>
      </div>

      {waitingFallback && (
        <div className="rounded-xl border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
          Read-only view: an Incharge is currently available for {activeLab.name}. Department Head fallback
          approvals unlock only when no Incharge is available.
        </div>
      )}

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

      {/* Days Loan Requests */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-slate-900">
            Days Loan Requests ({daysRequests.length})
          </h2>
          {daysQuery.isLoading && <span className="text-xs text-slate-500">Loading...</span>}
        </div>

        {daysRequests.length === 0 ? (
          <p className="text-sm text-slate-500">No pending Days loan requests.</p>
        ) : (
          <div className="space-y-3">
            {daysRequests.map((req) => {
              const isSelf =
                req.requestedBy === me?.id || (req.requestEditorIds ?? []).includes(me?.id ?? '');
              return (
                <article
                  key={req.id}
                  data-testid={`days-request-${req.id}`}
                  className="rounded-lg border border-slate-200 p-4 space-y-3"
                >
                  <div className="flex flex-wrap items-start justify-between gap-3">
                    <div>
                      <div className="flex items-center gap-2">
                        <span className="font-semibold text-slate-900">
                          {formatIssueRef(req.referenceNumber)}
                        </span>
                        <span className="rounded bg-indigo-50 px-2 py-0.5 text-xs font-medium text-indigo-700">
                          {req.durationDays} days
                        </span>
                        {daysCap.isFallback && (
                          <span className="rounded bg-amber-100 px-2 py-0.5 text-xs font-medium text-amber-800">
                            Fallback
                          </span>
                        )}
                      </div>
                      <p className="text-sm text-slate-700 mt-0.5">
                        Student: <span className="font-medium">{req.studentFullName}</span> ({req.studentRollNo})
                        {' · '}Requested by {req.requestedByName ?? 'Staff'} on {formatIstDateTime(req.requestedAt)}
                      </p>
                      {(req.purpose || req.projectGuideEmail) && (
                        <p className="text-xs text-slate-500 mt-1">
                          {req.purpose ? `Purpose: ${req.purpose}` : ''}
                          {req.purpose && req.projectGuideEmail ? ' · ' : ''}
                          {req.projectGuideEmail ? `Guide: ${req.projectGuideEmail}` : ''}
                        </p>
                      )}
                    </div>

                    <div className="flex items-center gap-2">
                      {daysCap.allowed && (
                        <>
                          <button
                            type="button"
                            disabled={isSelf || daysMutation.isPending}
                            onClick={() => daysMutation.mutate({ id: req.id, approve: true })}
                            title={isSelf ? 'Requester or editor cannot approve their own request' : undefined}
                            className="rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
                          >
                            {daysCap.isFallback ? 'Approve (Fallback)' : 'Approve'}
                          </button>
                          <button
                            type="button"
                            disabled={req.requestedBy === me?.id || daysMutation.isPending}
                            onClick={() => daysMutation.mutate({ id: req.id, approve: false })}
                            className="rounded-lg border border-red-300 bg-white px-3 py-1.5 text-sm font-medium text-red-700 hover:bg-red-50 disabled:opacity-50 cursor-pointer"
                          >
                            Reject
                          </button>
                        </>
                      )}
                    </div>
                  </div>

                  {isSelf && daysCap.allowed && (
                    <p className="text-xs text-amber-700">
                      Separation of duties: you requested or edited this request, so another approver must decide.
                    </p>
                  )}

                  <ul className="text-sm text-slate-700 bg-slate-50 rounded-lg p-3 space-y-1">
                    {req.lines.map((line) => (
                      <li key={line.id} className="flex justify-between gap-4">
                        <span>
                          <span className="font-mono text-xs text-slate-500 mr-2">{line.itemSku}</span>
                          {line.itemName}
                        </span>
                        <span className="font-medium">
                          {formatApiQuantity(line.quantityRequested)} {line.unitCode}{' '}
                          <span className="text-xs text-slate-500">
                            (avail: {formatApiQuantity(line.availableQty)})
                          </span>
                        </span>
                      </li>
                    ))}
                  </ul>
                </article>
              );
            })}
          </div>
        )}
      </div>

      {/* Reported Incidents */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-slate-900">
            Reported Incidents ({incidents.length})
          </h2>
          {incidentsQuery.isLoading && <span className="text-xs text-slate-500">Loading...</span>}
        </div>

        {incidents.length === 0 ? (
          <p className="text-sm text-slate-500">No reported incidents awaiting decision.</p>
        ) : (
          <div className="space-y-3">
            {incidents.map((inc) => {
              const isSelf = inc.reportedBy === me?.id;
              return (
                <article
                  key={inc.id}
                  data-testid={`incident-${inc.id}`}
                  className="rounded-lg border border-slate-200 p-4 space-y-3"
                >
                  <div className="flex flex-wrap items-start justify-between gap-3">
                    <div>
                      <div className="flex items-center gap-2">
                        <span className="font-semibold text-slate-900">{inc.itemName}</span>
                        <span className="rounded bg-rose-50 px-2 py-0.5 text-xs font-medium text-rose-700">
                          {inc.type} · {formatApiQuantity(inc.quantity)} {inc.unitCode}
                        </span>
                        {inc.assetTag && (
                          <span className="font-mono text-xs bg-slate-100 px-2 py-0.5 rounded">
                            {inc.assetTag}
                          </span>
                        )}
                        {inc.estimatedValue !== undefined && inc.estimatedValue !== null && (
                          <span className="text-xs font-medium text-slate-600">
                            Est. value: ₹{inc.estimatedValue}
                          </span>
                        )}
                      </div>
                      <p className="text-sm text-slate-700 mt-0.5">
                        {formatIssueRef(inc.issueReferenceNumber)} · Student: {inc.studentFullName} (
                        {inc.studentRollNo}) · Reported by {inc.reportedByName ?? 'Staff'} on{' '}
                        {formatIstDateTime(inc.reportedAt)}
                      </p>
                      <p className="text-xs text-slate-600 mt-1">Notes: {inc.notes}</p>
                    </div>
                  </div>

                  {incidentCap.allowed && (
                    <div className="flex flex-wrap items-center gap-2 pt-1">
                      <input
                        type="text"
                        aria-label={`Decision notes for ${inc.itemName}`}
                        placeholder="Decision notes (optional)"
                        value={incidentNotes[inc.id] ?? ''}
                        onChange={(e) =>
                          setIncidentNotes((prev) => ({ ...prev, [inc.id]: e.target.value }))
                        }
                        className="flex-1 min-w-48 rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
                      />
                      <button
                        type="button"
                        disabled={isSelf || incidentMutation.isPending}
                        onClick={() =>
                          incidentMutation.mutate({
                            id: inc.id,
                            decision: 'WriteOff',
                            notes: incidentNotes[inc.id]?.trim() || null,
                          })
                        }
                        className="rounded-lg bg-rose-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-rose-700 disabled:opacity-50 cursor-pointer"
                      >
                        Write off
                      </button>
                      <button
                        type="button"
                        disabled={isSelf || incidentMutation.isPending}
                        onClick={() =>
                          incidentMutation.mutate({
                            id: inc.id,
                            decision: 'Recovered',
                            notes: incidentNotes[inc.id]?.trim() || null,
                          })
                        }
                        className="rounded-lg bg-emerald-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-emerald-700 disabled:opacity-50 cursor-pointer"
                      >
                        Recovered
                      </button>
                      <button
                        type="button"
                        disabled={isSelf || incidentMutation.isPending}
                        onClick={() =>
                          incidentMutation.mutate({
                            id: inc.id,
                            decision: 'Reject',
                            notes: incidentNotes[inc.id]?.trim() || null,
                          })
                        }
                        className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50 cursor-pointer"
                      >
                        Reject
                      </button>
                    </div>
                  )}

                  {isSelf && incidentCap.allowed && (
                    <p className="text-xs text-amber-700">
                      Separation of duties: reporter cannot decide their own incident.
                    </p>
                  )}
                </article>
              );
            })}
          </div>
        )}
      </div>

      {/* Purchase Order Approvals */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-slate-900">
            Purchase Order Approvals ({purchaseOrders.length})
          </h2>
          {posQuery.isLoading && <span className="text-xs text-slate-500">Loading...</span>}
        </div>

        {purchaseOrders.length === 0 ? (
          <p className="text-sm text-slate-500">No purchase orders awaiting approval.</p>
        ) : (
          <div className="space-y-3">
            {purchaseOrders.map((po) => {
              const isSelf = po.requestedBy === me?.id;
              return (
                <article
                  key={po.id}
                  data-testid={`po-approval-${po.id}`}
                  className="rounded-lg border border-slate-200 p-4 space-y-3"
                >
                  <div className="flex flex-wrap items-start justify-between gap-3">
                    <div>
                      <div className="flex items-center gap-2">
                        <span className="font-semibold text-slate-900">{po.poNumber}</span>
                        <span className="text-sm text-slate-600">· {po.vendorName}</span>
                        {poCap.isFallback && (
                          <span className="rounded bg-amber-100 px-2 py-0.5 text-xs font-medium text-amber-800">
                            Fallback
                          </span>
                        )}
                      </div>
                      <p className="text-xs text-slate-500 mt-0.5">
                        Requested by {po.requestedByName ?? 'Staff'} on {formatIstDateTime(po.createdAt)}
                        {po.notes ? ` · ${po.notes}` : ''}
                      </p>
                    </div>

                    {poCap.allowed && (
                      <button
                        type="button"
                        disabled={isSelf || poMutation.isPending}
                        onClick={() => poMutation.mutate(po.id)}
                        className="rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
                      >
                        {poCap.isFallback ? 'Approve PO (Fallback)' : 'Approve PO'}
                      </button>
                    )}
                  </div>

                  {isSelf && poCap.allowed && (
                    <p className="text-xs text-amber-700">
                      Separation of duties: requester cannot approve their own purchase order.
                    </p>
                  )}

                  <ul className="text-sm text-slate-700 bg-slate-50 rounded-lg p-3 space-y-1">
                    {po.lines.map((line) => (
                      <li key={line.id} className="flex justify-between gap-4">
                        <span>
                          <span className="font-mono text-xs text-slate-500 mr-2">{line.itemSku}</span>
                          {line.itemName}
                        </span>
                        <span className="font-medium">
                          {formatApiQuantity(line.quantityOrdered)} {line.unitCode}
                          {line.unitCost !== undefined && line.unitCost !== null ? ` @ ₹${line.unitCost}` : ''}
                        </span>
                      </li>
                    ))}
                  </ul>
                </article>
              );
            })}
          </div>
        )}
      </div>
    </section>
  );
}

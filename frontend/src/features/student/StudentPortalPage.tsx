import { FormEvent, useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { getStudentIssues, getStudentProfile, updateStudentProfile } from '../../api/student';
import { ApiError, StudentIssue } from '../../api/types';
import { formatApiQuantity } from '../../lib/decimal';
import { formatDueCountdown, formatIstDateTime } from '../../lib/time';

const E164_PHONE_PATTERN = /^\+[1-9]\d{7,14}$/;
const OPEN_STATUSES = new Set(['Requested', 'Approved', 'Issued', 'PartiallyReturned']);
const HOLD_REASON_LABELS: Record<string, string> = {
  '0': 'Overdue',
  '1': 'Damage',
  '2': 'Manual',
  Overdue: 'Overdue',
  Damage: 'Damage',
  Manual: 'Manual',
};

function formatIssueRef(referenceNumber: number): string {
  return `ISS-${String(referenceNumber).padStart(6, '0')}`;
}

function formatHoldReason(reason: number | string): string {
  return HOLD_REASON_LABELS[String(reason)] ?? String(reason);
}

export function StudentPortalPage() {
  const queryClient = useQueryClient();
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [phoneInput, setPhoneInput] = useState('');
  const [predue, setPredue] = useState(true);
  const [receipts, setReceipts] = useState(true);
  const [formInitialized, setFormInitialized] = useState(false);
  const [saveMessage, setSaveMessage] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);

  useEffect(() => {
    const timer = window.setInterval(() => {
      setNowMs(Date.now());
    }, 1000);
    return () => window.clearInterval(timer);
  }, []);

  const profileQuery = useQuery({
    queryKey: ['student-profile'],
    queryFn: getStudentProfile,
  });

  const issuesQuery = useQuery({
    queryKey: ['student-issues'],
    queryFn: () => getStudentIssues(),
  });

  useEffect(() => {
    if (profileQuery.data && !formInitialized) {
      setPhoneInput(profileQuery.data.phone ?? '');
      setPredue(profileQuery.data.notifyPrefs.predue);
      setReceipts(profileQuery.data.notifyPrefs.receipts);
      setFormInitialized(true);
    }
  }, [profileQuery.data, formInitialized]);

  const updateMutation = useMutation({
    mutationFn: updateStudentProfile,
    onSuccess: (updated) => {
      queryClient.setQueryData(['student-profile'], updated);
      setPhoneInput(updated.phone ?? '');
      setPredue(updated.notifyPrefs.predue);
      setReceipts(updated.notifyPrefs.receipts);
      setSaveError(null);
      setSaveMessage('Contact details and notification preferences saved.');
    },
    onError: (error) => {
      setSaveMessage(null);
      setSaveError(
        error instanceof ApiError
          ? error.message
          : error instanceof Error
            ? error.message
            : 'Failed to update contact preferences.',
      );
    },
  });

  const handleSavePreferences = async (event: FormEvent) => {
    event.preventDefault();
    setSaveMessage(null);
    setSaveError(null);

    const trimmedPhone = phoneInput.trim();
    if (trimmedPhone && !E164_PHONE_PATTERN.test(trimmedPhone)) {
      setSaveError('Phone number must use E.164 format, e.g. +919876543210.');
      return;
    }

    await updateMutation.mutateAsync({
      phone: trimmedPhone || null,
      notifyPrefs: { predue, receipts },
    });
  };

  const profile = profileQuery.data;
  const issues = issuesQuery.data ?? [];
  const activeLoans: StudentIssue[] = issues.filter((issue) => OPEN_STATUSES.has(issue.status));
  const historyLoans: StudentIssue[] = issues.filter((issue) => !OPEN_STATUSES.has(issue.status));

  return (
    <section className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Student Portal</h1>
        <p className="text-sm text-slate-600">
          Read-only view of your active loans, IST due countdowns, holds, and consumption history.
        </p>
      </div>

      {profileQuery.isLoading && (
        <div className="rounded-xl bg-white border border-slate-200 p-6 text-sm text-slate-500">
          Loading student profile...
        </div>
      )}

      {profileQuery.isError && (
        <div role="alert" className="rounded-xl border border-red-200 bg-red-50 p-4 text-sm text-red-800">
          {(profileQuery.error as Error).message}
        </div>
      )}

      {profile && (
        <>
          {profile.activeHolds.length > 0 && (
            <div
              role="alert"
              aria-label="Active holds"
              className="rounded-xl border border-red-300 bg-red-50 p-4 space-y-2"
            >
              <div className="text-sm font-semibold text-red-900">
                Active Hold ({profile.activeHolds.length})
              </div>
              <ul className="space-y-1 text-sm text-red-800">
                {profile.activeHolds.map((hold, idx) => (
                  <li key={`${hold.placedAt}-${idx}`}>
                    <span className="font-medium">{formatHoldReason(hold.reason)}</span> ·{' '}
                    {hold.labId ? 'Lab-specific hold' : 'All labs'} · Placed{' '}
                    {formatIstDateTime(hold.placedAt)}
                  </li>
                ))}
              </ul>
            </div>
          )}

          <div className="grid grid-cols-1 lg:grid-cols-12 gap-5">
            <div className="lg:col-span-7 rounded-xl bg-white border border-slate-200 p-5 space-y-2">
              <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-500">
                Student Details
              </h2>
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 text-sm pt-1">
                <div>
                  <span className="text-slate-500">Name:</span>{' '}
                  <span className="font-medium text-slate-900">{profile.fullName}</span>
                </div>
                <div>
                  <span className="text-slate-500">Roll Number:</span>{' '}
                  <span className="font-mono font-medium text-slate-900">{profile.rollNo}</span>
                </div>
                <div>
                  <span className="text-slate-500">Program:</span>{' '}
                  <span className="text-slate-900">{profile.program}</span>
                </div>
                <div>
                  <span className="text-slate-500">Batch / Semester:</span>{' '}
                  <span className="text-slate-900">
                    {profile.batch}
                    {profile.semester !== null ? ` · Sem ${profile.semester}` : ''}
                  </span>
                </div>
                <div className="sm:col-span-2">
                  <span className="text-slate-500">Email:</span>{' '}
                  <span className="text-slate-900">{profile.email}</span>
                </div>
              </div>
            </div>

            <form
              onSubmit={handleSavePreferences}
              className="lg:col-span-5 rounded-xl bg-white border border-slate-200 p-5 space-y-3"
            >
              <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-500">
                Contact & Notifications
              </h2>

              {saveError && (
                <div
                  role="alert"
                  className="rounded-lg border border-red-200 bg-red-50 px-3 py-2 text-xs text-red-800"
                >
                  {saveError}
                </div>
              )}
              {saveMessage && (
                <div
                  role="status"
                  className="rounded-lg border border-emerald-200 bg-emerald-50 px-3 py-2 text-xs text-emerald-800"
                >
                  {saveMessage}
                </div>
              )}

              <label className="block text-sm">
                <span className="font-medium text-slate-700">Phone (E.164 format)</span>
                <input
                  type="tel"
                  value={phoneInput}
                  onChange={(e) => setPhoneInput(e.target.value)}
                  placeholder="+919876543210"
                  className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
                />
              </label>

              <div className="space-y-1.5 text-sm">
                <label className="flex items-center gap-2 cursor-pointer">
                  <input
                    type="checkbox"
                    checked={predue}
                    onChange={(e) => setPredue(e.target.checked)}
                    className="rounded border-slate-300 text-indigo-600 focus:ring-indigo-500"
                  />
                  <span className="text-slate-700">Pre-due reminder emails</span>
                </label>

                <label className="flex items-center gap-2 cursor-pointer">
                  <input
                    type="checkbox"
                    checked={receipts}
                    onChange={(e) => setReceipts(e.target.checked)}
                    className="rounded border-slate-300 text-indigo-600 focus:ring-indigo-500"
                  />
                  <span className="text-slate-700">Issue & return receipt emails</span>
                </label>

                <p className="text-xs text-slate-500">
                  Overdue notices are always sent and cannot be disabled.
                </p>
              </div>

              <button
                type="submit"
                disabled={updateMutation.isPending}
                className="w-full rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
              >
                {updateMutation.isPending ? 'Saving...' : 'Save contact preferences'}
              </button>
            </form>
          </div>
        </>
      )}

      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-slate-900">Active Loans</h2>
          <span className="text-xs text-slate-500">{activeLoans.length} active</span>
        </div>

        {issuesQuery.isLoading && (
          <p className="text-sm text-slate-500">Loading your loans...</p>
        )}
        {issuesQuery.isError && (
          <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-800">
            {(issuesQuery.error as Error).message}
          </div>
        )}
        {issuesQuery.data && activeLoans.length === 0 && (
          <p className="text-sm text-slate-500">You have no active lab loans.</p>
        )}
        {activeLoans.length > 0 && (
          <div className="space-y-3">
            {activeLoans.map((issue) => {
              const countdown = formatDueCountdown(issue.dueAt, nowMs);
              return (
                <article
                  key={issue.id}
                  className="rounded-xl border border-slate-200 p-4 space-y-3"
                >
                  <div className="flex flex-wrap items-start justify-between gap-3">
                    <div>
                      <div className="flex items-center gap-2">
                        <span className="font-mono text-sm font-semibold text-slate-900">
                          {formatIssueRef(issue.referenceNumber)}
                        </span>
                        <span className="rounded-full bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-700">
                          {issue.issueType} · {issue.status}
                        </span>
                      </div>
                      <div className="text-sm text-slate-600 mt-0.5">
                        {issue.labName}
                        {issue.purpose ? ` · ${issue.purpose}` : ''}
                      </div>
                    </div>

                    <div className="text-right space-y-1">
                      <span
                        className={`inline-flex rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                          countdown.isOverdue
                            ? 'bg-red-100 text-red-800'
                            : countdown.isDueSoon
                              ? 'bg-amber-100 text-amber-800'
                              : 'bg-indigo-50 text-indigo-700'
                        }`}
                      >
                        {countdown.label}
                      </span>
                      <div className="text-xs text-slate-500">
                        Due: {formatIstDateTime(issue.dueAt)}
                      </div>
                      {issue.issuedAt && (
                        <div className="text-xs text-slate-400">
                          Issued: {formatIstDateTime(issue.issuedAt)}
                        </div>
                      )}
                    </div>
                  </div>

                  <ul className="divide-y divide-slate-100 border-t border-slate-100 pt-2 text-sm">
                    {issue.lines.map((line) => (
                      <li
                        key={line.id}
                        className="py-1.5 flex flex-wrap items-center justify-between gap-2"
                      >
                        <div>
                          <span className="font-medium text-slate-900">{line.itemName}</span>{' '}
                          <span className="font-mono text-xs text-slate-500">({line.itemSku})</span>
                          {line.assetTag && (
                            <span className="ml-2 rounded bg-slate-100 px-1.5 py-0.5 font-mono text-xs text-slate-700">
                              {line.assetTag}
                            </span>
                          )}
                        </div>
                        <div className="font-mono text-xs text-slate-700">
                          Issued {formatApiQuantity(line.quantityIssued)} {line.unitCode}
                          {' · '}Returned {formatApiQuantity(line.quantityReturned)}
                          {' · '}Consumed {formatApiQuantity(line.quantityConsumed)}
                        </div>
                      </li>
                    ))}
                  </ul>
                </article>
              );
            })}
          </div>
        )}
      </div>

      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-slate-900">
            Receipts & Consumption History
          </h2>
          <span className="text-xs text-slate-500">{historyLoans.length} record(s)</span>
        </div>

        {issuesQuery.data && historyLoans.length === 0 && (
          <p className="text-sm text-slate-500">No closed loans or consumption history yet.</p>
        )}

        {historyLoans.length > 0 && (
          <div className="overflow-x-auto rounded-xl border border-slate-200">
            <table className="min-w-full divide-y divide-slate-200 text-sm">
              <thead className="bg-slate-50 text-left text-xs font-semibold uppercase tracking-wider text-slate-500">
                <tr>
                  <th className="px-4 py-2.5">Reference</th>
                  <th className="px-4 py-2.5">Lab</th>
                  <th className="px-4 py-2.5">Status</th>
                  <th className="px-4 py-2.5">Issued / Closed (IST)</th>
                  <th className="px-4 py-2.5">Items & Consumption</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 bg-white">
                {historyLoans.map((issue) => (
                  <tr key={issue.id}>
                    <td className="px-4 py-3 font-mono text-xs font-medium text-slate-900 whitespace-nowrap">
                      {formatIssueRef(issue.referenceNumber)}
                      <div className="font-sans text-slate-500">{issue.issueType}</div>
                    </td>
                    <td className="px-4 py-3 text-slate-700">{issue.labName}</td>
                    <td className="px-4 py-3">
                      <span className="inline-flex rounded-full bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-800">
                        {issue.status}
                      </span>
                    </td>
                    <td className="px-4 py-3 text-xs text-slate-600 whitespace-nowrap">
                      <div>Issued: {formatIstDateTime(issue.issuedAt)}</div>
                      <div>Closed: {formatIstDateTime(issue.closedAt)}</div>
                    </td>
                    <td className="px-4 py-3 text-xs text-slate-700 space-y-1">
                      {issue.lines.map((line) => (
                        <div key={line.id}>
                          <span className="font-medium text-slate-900">{line.itemName}</span>:{' '}
                          <span className="font-mono">
                            Issued {formatApiQuantity(line.quantityIssued)} {line.unitCode}, Returned{' '}
                            {formatApiQuantity(line.quantityReturned)}, Consumed{' '}
                            {formatApiQuantity(line.quantityConsumed)}
                          </span>
                        </div>
                      ))}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </section>
  );
}

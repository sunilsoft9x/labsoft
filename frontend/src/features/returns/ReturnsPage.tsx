import { FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { listLabIssues, scanCode } from '../../api/inventory';
import { ApiError, LabIssue, LabIssueLine, LineResult } from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { hasLabPermission } from '../../auth/permissions';
import { computeLineOutstanding, formatApiQuantity, parseQuantityThousandths } from '../../lib/decimal';
import { formatDueCountdown, formatIstDateTime } from '../../lib/time';
import { ReturnSettleDialog, ReturnTarget } from './ReturnSettleDialog';

type ScanFilter =
  | { kind: 'student'; id: string; label: string }
  | { kind: 'item'; id: string; label: string }
  | { kind: 'asset'; id: string; label: string };

interface ReturnConfirmation {
  issueRef: string;
  itemName: string;
  itemSku: string;
  assetTag: string | null;
  unitCode: string;
  isConsumable: boolean;
  result: LineResult;
}

const LINE_STATUS_LABELS: Record<string, string> = {
  '0': 'Open',
  '1': 'Closed',
  Open: 'Open',
  Closed: 'Closed',
};

const ISSUE_STATUS_LABELS: Record<string, string> = {
  '0': 'Requested',
  '1': 'Approved',
  '2': 'Rejected',
  '3': 'Cancelled',
  '4': 'Issued',
  '5': 'PartiallyReturned',
  '6': 'Closed',
  Requested: 'Requested',
  Approved: 'Approved',
  Rejected: 'Rejected',
  Cancelled: 'Cancelled',
  Issued: 'Issued',
  PartiallyReturned: 'PartiallyReturned',
  Closed: 'Closed',
};

function formatLineStatus(status: number | string): string {
  return LINE_STATUS_LABELS[String(status)] ?? String(status);
}

function formatIssueStatus(status: number | string): string {
  return ISSUE_STATUS_LABELS[String(status)] ?? String(status);
}

function formatIssueRef(referenceNumber: number): string {
  return `ISS-${String(referenceNumber).padStart(6, '0')}`;
}

export function ReturnsPage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();
  const labId = activeLab?.id ?? '';

  const scanInputRef = useRef<HTMLInputElement | null>(null);
  const [scanInput, setScanInput] = useState('');
  const [scanError, setScanError] = useState<string | null>(null);
  const [scanInfo, setScanInfo] = useState<string | null>(null);
  const [isScanning, setIsScanning] = useState(false);
  const [scanFilter, setScanFilter] = useState<ScanFilter | null>(null);
  const [dialogTarget, setDialogTarget] = useState<ReturnTarget | null>(null);
  const [confirmation, setConfirmation] = useState<ReturnConfirmation | null>(null);
  const [nowMs, setNowMs] = useState(() => Date.now());

  const canProcessReturns = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'return.process', ['full']),
  );

  const focusScanInput = useCallback(() => {
    scanInputRef.current?.focus();
    window.requestAnimationFrame(() => {
      scanInputRef.current?.focus();
    });
  }, []);

  useEffect(() => {
    const timer = window.setInterval(() => setNowMs(Date.now()), 10_000);
    return () => window.clearInterval(timer);
  }, []);

  useEffect(() => {
    setScanInput('');
    setScanError(null);
    setScanInfo(null);
    setScanFilter(null);
    setDialogTarget(null);
    setConfirmation(null);
    focusScanInput();
  }, [labId, focusScanInput]);

  useEffect(() => {
    const handleKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key === 'Escape') {
        if (dialogTarget) {
          event.preventDefault();
          setDialogTarget(null);
          focusScanInput();
          return;
        }
        if (scanFilter || scanInput) {
          event.preventDefault();
          setScanFilter(null);
          setScanInput('');
          setScanError(null);
          setScanInfo(null);
          focusScanInput();
        }
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [dialogTarget, scanFilter, scanInput, focusScanInput]);

  const issuesQuery = useQuery({
    queryKey: ['lab-open-issues', labId, scanFilter?.kind ?? 'all', scanFilter?.id ?? ''],
    queryFn: () =>
      listLabIssues(labId, {
        status: 'open',
        studentId: scanFilter?.kind === 'student' ? scanFilter.id : undefined,
        itemId: scanFilter?.kind === 'item' ? scanFilter.id : undefined,
        assetUnitId: scanFilter?.kind === 'asset' ? scanFilter.id : undefined,
      }),
    enabled: Boolean(labId),
  });

  const handleScanSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const code = scanInput.trim();
    if (!code || !labId || isScanning) {
      return;
    }

    setScanInput('');
    setScanError(null);
    setScanInfo(null);
    setIsScanning(true);

    try {
      const result = await scanCode(labId, code);
      if (result.type === 'student') {
        setScanFilter({
          kind: 'student',
          id: result.student.id,
          label: `${result.student.fullName} (${result.student.rollNo})`,
        });
        setScanInfo(`Showing open issues for ${result.student.fullName} (${result.student.rollNo}).`);
      } else if (result.type === 'item') {
        setScanFilter({
          kind: 'item',
          id: result.item.id,
          label: `${result.item.name} (${result.item.sku})`,
        });
        setScanInfo(`Showing open lines for ${result.item.name} (${result.item.sku}).`);
      } else if (result.type === 'asset') {
        if (result.assetUnit.status !== 'Issued') {
          setScanError(
            `Asset ${result.assetUnit.assetTag} (${result.assetUnit.itemName}) is ${result.assetUnit.status} and has no open issue line.`,
          );
          return;
        }
        const assetFilter: ScanFilter = {
          kind: 'asset',
          id: result.assetUnit.id,
          label: `Asset ${result.assetUnit.assetTag} (${result.assetUnit.itemName})`,
        };
        setScanFilter(assetFilter);

        const matchingIssues = await listLabIssues(labId, {
          status: 'open',
          assetUnitId: result.assetUnit.id,
        });
        queryClient.setQueryData(
          ['lab-open-issues', labId, 'asset', result.assetUnit.id],
          matchingIssues,
        );

        const matchedIssue = matchingIssues[0];
        const matchedLine = matchedIssue?.lines.find(
          (line) =>
            line.assetUnitId === result.assetUnit.id && line.lineStatus === 'Open',
        );
        if (matchedIssue && matchedLine) {
          setDialogTarget({ issue: matchedIssue, line: matchedLine });
          setScanInfo(`Loaded ${result.assetUnit.assetTag} for return.`);
        } else {
          setScanError(`No open issue line found for asset ${result.assetUnit.assetTag}.`);
        }
      } else if (result.type === 'location') {
        setScanInfo(
          `Location ${result.location.code} (${result.location.level}) scanned. Scan a student roll number, item, or asset label.`,
        );
      }
    } catch (error) {
      setScanError(
        error instanceof ApiError
          ? error.status === 404
            ? `Code "${code}" was not found in ${activeLab?.name ?? 'this lab'}.`
            : error.message
          : error instanceof Error
            ? error.message
            : 'Scan failed.',
      );
    } finally {
      setIsScanning(false);
      focusScanInput();
    }
  };

  const handleClearFilter = () => {
    setScanFilter(null);
    setScanError(null);
    setScanInfo(null);
    focusScanInput();
  };

  const handleReturnSuccess = async (target: ReturnTarget, result: LineResult) => {
    setDialogTarget(null);
    setConfirmation({
      issueRef: formatIssueRef(target.issue.referenceNumber),
      itemName: target.line.itemName,
      itemSku: target.line.itemSku,
      assetTag: target.line.assetTag,
      unitCode: target.line.unitCode,
      isConsumable: target.line.kind === 'Consumable',
      result,
    });
    if (scanFilter?.kind === 'asset' && scanFilter.id === target.line.assetUnitId) {
      setScanFilter(null);
      setScanInfo(null);
    }
    await queryClient.invalidateQueries({ queryKey: ['lab-open-issues', labId] });
    focusScanInput();
  };

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Returns & Settlement</h1>
        <p className="mt-2 text-sm text-slate-600">
          No active laboratory is assigned to your account.
        </p>
      </section>
    );
  }

  const issues = issuesQuery.data ?? [];

  return (
    <section className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold text-slate-900">Returns & Settlement</h1>
          <p className="text-sm text-slate-600">
            Scan a student roll number, item SKU, or serialised asset label to process returns in{' '}
            {activeLab.name}.
          </p>
        </div>
      </div>

      {confirmation && (
        <div
          role="status"
          aria-live="polite"
          className="rounded-xl border border-emerald-300 bg-emerald-50 px-5 py-4 space-y-1"
        >
          <div className="text-sm font-semibold text-emerald-950">
            {confirmation.isConsumable ? 'Settled' : 'Returned'} {confirmation.itemName} (
            <span className="font-mono">{confirmation.itemSku}</span>
            {confirmation.assetTag ? ` · Asset ${confirmation.assetTag}` : ''}) on{' '}
            <span className="font-mono">{confirmation.issueRef}</span>
          </div>
          <div className="text-xs text-emerald-900">
            {confirmation.isConsumable ? (
              <>
                <span className="font-mono font-semibold">
                  {formatApiQuantity(confirmation.result.quantityReturned)} {confirmation.unitCode}
                </span>{' '}
                returned to shelf,{' '}
                <span className="font-mono font-semibold">
                  {formatApiQuantity(confirmation.result.quantityConsumed)} {confirmation.unitCode}
                </span>{' '}
                recorded as consumed
              </>
            ) : (
              <>
                <span className="font-mono font-semibold">
                  {formatApiQuantity(confirmation.result.quantityReturned)} {confirmation.unitCode}
                </span>{' '}
                returned to shelf
              </>
            )}{' '}
            · Line {formatLineStatus(confirmation.result.lineStatus)} · Issue{' '}
            {formatIssueStatus(confirmation.result.issueStatus)} · Shelf now{' '}
            <span className="font-mono">
              {formatApiQuantity(confirmation.result.availableQty)} /{' '}
              {formatApiQuantity(confirmation.result.totalQty)} {confirmation.unitCode}
            </span>
          </div>
        </div>
      )}

      <form
        onSubmit={handleScanSubmit}
        className="rounded-xl bg-white border border-slate-200 p-4 space-y-2.5"
      >
        <div className="flex flex-col sm:flex-row gap-3">
          <label className="flex-1 block">
            <span className="sr-only">Scan student roll number, item SKU, or asset tag</span>
            <input
              ref={scanInputRef}
              data-testid="returns-scan-input"
              type="text"
              autoFocus
              value={scanInput}
              onChange={(e) => setScanInput(e.target.value)}
              placeholder="Scan student roll no (10 digits), LS1:I:<sku>, or LS1:A:<asset_tag>..."
              aria-label="Scan code"
              className="w-full rounded-lg border border-slate-300 px-3.5 py-2.5 text-sm font-mono focus:outline-none focus:ring-2 focus:ring-indigo-500"
            />
          </label>
          <button
            type="submit"
            disabled={isScanning || !scanInput.trim()}
            className="rounded-lg bg-indigo-600 px-5 py-2.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
          >
            {isScanning ? 'Scanning...' : 'Find'}
          </button>
          {scanFilter && (
            <button
              type="button"
              onClick={handleClearFilter}
              className="rounded-lg border border-slate-300 bg-white px-4 py-2.5 text-sm font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
            >
              Show All Open
            </button>
          )}
        </div>

        {scanFilter && (
          <div className="flex items-center gap-2 text-xs text-indigo-800">
            <span className="rounded-full bg-indigo-50 border border-indigo-200 px-2.5 py-0.5 font-medium">
              Filter: {scanFilter.label}
            </span>
          </div>
        )}

        {scanError && (
          <div
            role="alert"
            className="rounded-lg border border-red-200 bg-red-50 px-3.5 py-2 text-sm text-red-800"
          >
            {scanError}
          </div>
        )}
        {scanInfo && !scanError && <div className="text-xs text-slate-600">{scanInfo}</div>}
      </form>

      {issuesQuery.isLoading ? (
        <div className="rounded-xl bg-white border border-slate-200 p-6 text-sm text-slate-500">
          Loading open issues for {activeLab.name}...
        </div>
      ) : issuesQuery.isError ? (
        <div
          role="alert"
          className="rounded-xl border border-red-200 bg-red-50 p-4 text-sm text-red-800"
        >
          {issuesQuery.error instanceof Error
            ? issuesQuery.error.message
            : 'Failed to load open issues.'}
        </div>
      ) : issues.length === 0 ? (
        <div className="rounded-xl bg-white border border-slate-200 p-8 text-center text-sm text-slate-500">
          {scanFilter
            ? `No open issues match ${scanFilter.label}.`
            : `No open issues in ${activeLab.name}.`}
        </div>
      ) : (
        <div className="space-y-4">
          {issues.map((issue: LabIssue) => {
            const countdown = formatDueCountdown(issue.dueAt, nowMs);
            return (
              <article
                key={issue.id}
                className="rounded-xl bg-white border border-slate-200 overflow-hidden"
              >
                <div className="bg-slate-50 border-b border-slate-200 px-5 py-3 flex flex-wrap items-center justify-between gap-3">
                  <div className="space-y-0.5">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-mono text-sm font-semibold text-slate-900">
                        {formatIssueRef(issue.referenceNumber)}
                      </span>
                      <span className="rounded-full bg-slate-200 px-2 py-0.5 text-[11px] font-medium text-slate-700">
                        {issue.issueType} · {issue.status}
                      </span>
                      {countdown.isOverdue && (
                        <span className="rounded-full bg-red-100 border border-red-200 px-2 py-0.5 text-[11px] font-semibold text-red-800">
                          Overdue
                        </span>
                      )}
                    </div>
                    <div className="text-xs text-slate-600">
                      <span className="font-medium text-slate-900">{issue.studentFullName}</span> ·{' '}
                      <span className="font-mono">{issue.studentRollNo}</span> ·{' '}
                      {issue.studentProgram} ({issue.studentBatch})
                    </div>
                  </div>

                  <div className="text-right text-xs">
                    <div
                      className={`font-medium ${
                        countdown.isOverdue ? 'text-red-700' : 'text-slate-700'
                      }`}
                    >
                      {countdown.label}
                    </div>
                    <div className="text-slate-500">
                      Due {formatIstDateTime(issue.dueAt)}
                    </div>
                  </div>
                </div>

                <div className="overflow-x-auto">
                  <table className="min-w-full divide-y divide-slate-200 text-sm">
                    <thead className="bg-white text-left text-xs font-semibold uppercase tracking-wider text-slate-500">
                      <tr>
                        <th className="px-4 py-2.5">Item</th>
                        <th className="px-4 py-2.5">Kind</th>
                        <th className="px-4 py-2.5 text-right">Issued</th>
                        <th className="px-4 py-2.5 text-right">Returned</th>
                        <th className="px-4 py-2.5 text-right">Outstanding</th>
                        <th className="px-4 py-2.5 text-right">Action</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-slate-100 bg-white">
                      {issue.lines.map((line: LabIssueLine) => {
                        const outstanding = computeLineOutstanding(
                          line.quantityIssued,
                          line.quantityReturned,
                          line.quantityConsumed,
                          line.quantityIncident,
                        );
                        const isLineOpen = line.lineStatus === 'Open';
                        const incidentT = parseQuantityThousandths(String(line.quantityIncident)) ?? 0;
                        const matchesFilter =
                          (scanFilter?.kind === 'item' && line.itemId === scanFilter.id) ||
                          (scanFilter?.kind === 'asset' && line.assetUnitId === scanFilter.id);

                        return (
                          <tr
                            key={line.id}
                            className={matchesFilter ? 'bg-indigo-50/50' : undefined}
                          >
                            <td className="px-4 py-3">
                              <div className="font-medium text-slate-900">{line.itemName}</div>
                              <div className="font-mono text-xs text-slate-500">
                                {line.itemSku}
                                {line.assetTag ? ` · Asset ${line.assetTag}` : ''}
                              </div>
                            </td>
                            <td className="px-4 py-3 text-xs text-slate-600">
                              <span>{line.kind}</span>
                              {line.tracking === 'Serialised' && (
                                <span className="ml-1.5 rounded bg-slate-100 px-1.5 py-0.5 text-[11px] font-medium text-slate-700">
                                  Serialised
                                </span>
                              )}
                              {incidentT > 0 && (
                                <div className="text-[11px] text-amber-700 mt-0.5">
                                  Incident: {formatApiQuantity(line.quantityIncident)} {line.unitCode}
                                </div>
                              )}
                            </td>
                            <td className="px-4 py-3 text-right font-mono text-xs text-slate-700 whitespace-nowrap">
                              {formatApiQuantity(line.quantityIssued)} {line.unitCode}
                            </td>
                            <td className="px-4 py-3 text-right font-mono text-xs text-slate-700 whitespace-nowrap">
                              {formatApiQuantity(line.quantityReturned)} {line.unitCode}
                            </td>
                            <td className="px-4 py-3 text-right font-mono text-xs font-semibold text-slate-900 whitespace-nowrap">
                              {outstanding} {line.unitCode}
                            </td>
                            <td className="px-4 py-3 text-right whitespace-nowrap">
                              {isLineOpen && canProcessReturns ? (
                                <button
                                  type="button"
                                  onClick={() => setDialogTarget({ issue, line })}
                                  className="rounded-lg bg-indigo-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-indigo-700 cursor-pointer"
                                >
                                  {line.kind === 'Consumable' ? 'Settle' : 'Return'}
                                </button>
                              ) : (
                                <span className="rounded-full bg-slate-100 px-2.5 py-0.5 text-xs font-medium text-slate-600">
                                  {line.lineStatus}
                                </span>
                              )}
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
              </article>
            );
          })}
        </div>
      )}

      <ReturnSettleDialog
        target={dialogTarget}
        onClose={() => {
          setDialogTarget(null);
          focusScanInput();
        }}
        onSuccess={(target, result) => void handleReturnSuccess(target, result)}
      />
    </section>
  );
}

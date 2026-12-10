import { FormEvent, KeyboardEvent, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { createIdempotencyKey } from '../../api/client';
import {
  createHourlyIssue,
  getItemAssets,
  getLabSettings,
  listLabCourses,
  listUnits,
  scanCode,
} from '../../api/inventory';
import { lookupStudent } from '../../api/student';
import {
  ApiError,
  AssetUnit,
  IdentificationMethod,
  Item,
  StudentHold,
  StudentLookup,
  StudentOpenIssue,
} from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import {
  addQuantities,
  formatApiQuantity,
  isValidQuantity,
  parseQuantityThousandths,
} from '../../lib/decimal';
import { formatDueCountdown, formatIstDateTime } from '../../lib/time';

interface BasketLine {
  key: string;
  itemId: string;
  sku: string;
  name: string;
  tracking: 'Bulk' | 'Serialised';
  unitCode: string;
  allowsFraction: boolean;
  availableQty: number | string;
  assetUnitId: string | null;
  assetTag: string | null;
  qty: string;
}

interface PendingSerialChoice {
  item: Item;
  assets: AssetUnit[];
}

interface SuccessReceipt {
  reference: string;
  dueAt: string;
}

const HOLD_REASON_LABELS: Record<string, string> = {
  '0': 'Overdue',
  '1': 'Damage',
  '2': 'Manual',
  Overdue: 'Overdue',
  Damage: 'Damage',
  Manual: 'Manual',
};

const ISSUE_TYPE_LABELS: Record<string, string> = {
  '0': 'Hourly',
  '1': 'Days',
  Hourly: 'Hourly',
  Days: 'Days',
};

const ISSUE_STATUS_LABELS: Record<string, string> = {
  '0': 'Requested',
  '1': 'Approved',
  '2': 'Rejected',
  '3': 'Cancelled',
  '4': 'Issued',
  '5': 'PartiallyReturned',
  '6': 'Closed',
};

function formatHoldReason(reason: number | string): string {
  return HOLD_REASON_LABELS[String(reason)] ?? String(reason);
}

function formatIssueType(type: number | string): string {
  return ISSUE_TYPE_LABELS[String(type)] ?? String(type);
}

function formatIssueStatus(status: number | string): string {
  return ISSUE_STATUS_LABELS[String(status)] ?? String(status);
}

function formatIssueRef(referenceNumber: number): string {
  return `ISS-${String(referenceNumber).padStart(6, '0')}`;
}

function isBlockingHold(hold: StudentHold, labId: string): boolean {
  return hold.labId === null || hold.labId === labId;
}

function formatIssueError(error: unknown): string {
  if (!(error instanceof ApiError)) {
    return error instanceof Error ? error.message : 'Failed to create issue.';
  }

  const problem = error.problem;
  const code = problem?.title;
  const detail = problem?.detail;

  switch (code) {
    case 'limit_exceeded': {
      const itemName = problem?.itemName ?? 'this item';
      const limit = problem?.limit ?? '?';
      const outstanding = problem?.outstanding ?? '0';
      return `Limit exceeded for ${String(itemName)}: limit is ${String(limit)}, and ${String(outstanding)} is already out.`;
    }
    case 'insufficient_stock':
      return detail ? `Insufficient stock: ${detail}` : 'Insufficient stock available.';
    case 'invalid_asset':
      return detail ? `Asset unavailable: ${detail}` : 'Selected asset is not available.';
    case 'student_hold':
      return detail ? `Student hold active: ${detail}` : 'Student has an active hold.';
    case 'lab_closed':
      return detail
        ? `Lab is closed: ${detail} Issues are only permitted during lab open hours (IST).`
        : 'Lab is currently closed.';
    case 'invalid_course':
      return detail ? `Invalid course: ${detail}` : 'Selected course is not mapped to this lab.';
    default:
      return error.message;
  }
}

export function DeskPage() {
  const { activeLab } = useAuth();
  const labId = activeLab?.id ?? '';

  const scanInputRef = useRef<HTMLInputElement | null>(null);
  const qtyInputRefs = useRef<Map<string, HTMLInputElement>>(new Map());
  const scanBurstStartRef = useRef<number | null>(null);
  const hadFailedSubmitRef = useRef(false);

  const [scanInput, setScanInput] = useState('');
  const [scanError, setScanError] = useState<string | null>(null);
  const [scanInfo, setScanInfo] = useState<string | null>(null);
  const [isScanning, setIsScanning] = useState(false);

  const [student, setStudent] = useState<StudentLookup | null>(null);
  const [identificationMethod, setIdentificationMethod] =
    useState<IdentificationMethod>('IdCardScan');
  const [basket, setBasket] = useState<BasketLine[]>([]);
  const [focusedQtyIndex, setFocusedQtyIndex] = useState(0);
  const [pendingSerialChoice, setPendingSerialChoice] = useState<PendingSerialChoice | null>(null);

  const [courseId, setCourseId] = useState('');
  const [durationMinutes, setDurationMinutes] = useState<string>('');
  const [purpose, setPurpose] = useState('');
  const [idempotencyKey, setIdempotencyKey] = useState(() => createIdempotencyKey());
  const [submitError, setSubmitError] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [successReceipt, setSuccessReceipt] = useState<SuccessReceipt | null>(null);
  const [nowMs, setNowMs] = useState(() => Date.now());

  const unitsQuery = useQuery({
    queryKey: ['units'],
    queryFn: listUnits,
    enabled: Boolean(labId),
  });

  const settingsQuery = useQuery({
    queryKey: ['lab-settings', labId],
    queryFn: () => getLabSettings(labId),
    enabled: Boolean(labId),
  });

  const coursesQuery = useQuery({
    queryKey: ['lab-courses', labId],
    queryFn: () => listLabCourses(labId),
    enabled: Boolean(labId),
  });

  const unitsByCode = useMemo(() => {
    const map = new Map<string, boolean>();
    if (Array.isArray(unitsQuery.data)) {
      for (const unit of unitsQuery.data) {
        map.set(unit.code, unit.allowsFraction);
      }
    }
    return map;
  }, [unitsQuery.data]);

  const activeMappedCourses = useMemo(
    () =>
      Array.isArray(coursesQuery.data)
        ? coursesQuery.data.filter((course) => course.isActive !== false)
        : [],
    [coursesQuery.data],
  );

  const defaultDuration = settingsQuery.data?.hourlyDefaultMin ?? 120;

  useEffect(() => {
    if (settingsQuery.data && durationMinutes === '') {
      setDurationMinutes(String(settingsQuery.data.hourlyDefaultMin));
    }
  }, [settingsQuery.data, durationMinutes]);

  useEffect(() => {
    const timer = window.setInterval(() => setNowMs(Date.now()), 10_000);
    return () => window.clearInterval(timer);
  }, []);

  useEffect(() => {
    if (!successReceipt) {
      return;
    }
    const timer = window.setTimeout(() => {
      setSuccessReceipt(null);
    }, 5000);
    return () => window.clearTimeout(timer);
  }, [successReceipt]);

  const focusScanInput = useCallback(() => {
    scanInputRef.current?.focus();
    window.requestAnimationFrame(() => {
      scanInputRef.current?.focus();
    });
  }, []);

  useEffect(() => {
    focusScanInput();
  }, [labId, focusScanInput]);

  // Reset desk state when switching active lab
  useEffect(() => {
    setStudent(null);
    setBasket([]);
    setCourseId('');
    setPurpose('');
    setDurationMinutes('');
    setScanError(null);
    setScanInfo(null);
    setSubmitError(null);
    setPendingSerialChoice(null);
    setIdempotencyKey(createIdempotencyKey());
    hadFailedSubmitRef.current = false;
  }, [labId]);

  const refreshIdempotencyIfDirty = useCallback(() => {
    if (hadFailedSubmitRef.current) {
      hadFailedSubmitRef.current = false;
      setIdempotencyKey(createIdempotencyKey());
    }
  }, []);

  const clearDesk = useCallback(() => {
    setStudent(null);
    setBasket([]);
    setCourseId('');
    setPurpose('');
    setDurationMinutes(String(defaultDuration));
    setScanInput('');
    setScanError(null);
    setScanInfo(null);
    setSubmitError(null);
    setPendingSerialChoice(null);
    setFocusedQtyIndex(0);
    setIdentificationMethod('IdCardScan');
    scanBurstStartRef.current = null;
    hadFailedSubmitRef.current = false;
    setIdempotencyKey(createIdempotencyKey());
    focusScanInput();
  }, [defaultDuration, focusScanInput]);

  const blockingHolds = useMemo(
    () => (student ? student.activeHolds.filter((hold) => isBlockingHold(hold, labId)) : []),
    [student, labId],
  );
  const hasBlockingHold = blockingHolds.length > 0;

  const hasInvalidLine = useMemo(
    () =>
      basket.some((line) =>
        line.tracking === 'Serialised' ? false : !isValidQuantity(line.qty, line.allowsFraction),
      ),
    [basket],
  );

  const canConfirm = Boolean(
    labId &&
      student &&
      !hasBlockingHold &&
      basket.length > 0 &&
      !hasInvalidLine &&
      !isSubmitting,
  );

  const addBulkItem = useCallback(
    (item: Item) => {
      const allowsFraction = unitsByCode.get(item.unitCode) ?? false;
      refreshIdempotencyIfDirty();
      setSubmitError(null);
      setBasket((prev) => {
        const existingIndex = prev.findIndex(
          (line) => line.itemId === item.id && line.assetUnitId === null,
        );
        if (existingIndex >= 0) {
          const existing = prev[existingIndex];
          const incremented = addQuantities(existing.qty, '1');
          const nextQty = incremented ? incremented.replace(/\.000$/, '') : existing.qty;
          const updated = [...prev];
          updated[existingIndex] = { ...existing, qty: nextQty };
          return updated;
        }
        return [
          ...prev,
          {
            key: `item-${item.id}`,
            itemId: item.id,
            sku: item.sku,
            name: item.name,
            tracking: 'Bulk',
            unitCode: item.unitCode,
            allowsFraction,
            availableQty: item.availableQty,
            assetUnitId: null,
            assetTag: null,
            qty: '1',
          },
        ];
      });
    },
    [unitsByCode, refreshIdempotencyIfDirty],
  );

  const addSerialisedAsset = useCallback(
    (asset: AssetUnit) => {
      if (asset.status !== 'Available') {
        setScanError(`Asset ${asset.assetTag} is ${asset.status} and cannot be issued.`);
        return;
      }
      refreshIdempotencyIfDirty();
      setSubmitError(null);
      setBasket((prev) => {
        if (prev.some((line) => line.assetUnitId === asset.id)) {
          setScanError(`Asset ${asset.assetTag} is already in the basket.`);
          return prev;
        }
        return [
          ...prev,
          {
            key: `asset-${asset.id}`,
            itemId: asset.itemId,
            sku: asset.itemSku,
            name: asset.itemName,
            tracking: 'Serialised',
            unitCode: 'pcs',
            allowsFraction: false,
            availableQty: 1,
            assetUnitId: asset.id,
            assetTag: asset.assetTag,
            qty: '1',
          },
        ];
      });
      setPendingSerialChoice(null);
    },
    [refreshIdempotencyIfDirty],
  );

  const handleScanSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const code = scanInput.trim();
    if (!code || !labId || isScanning) {
      return;
    }

    const elapsedMs =
      scanBurstStartRef.current !== null ? Date.now() - scanBurstStartRef.current : 0;
    scanBurstStartRef.current = null;

    setScanInput('');
    setScanError(null);
    setScanInfo(null);
    setSuccessReceipt(null);
    setIsScanning(true);

    try {
      const result = await scanCode(labId, code);
      if (result.type === 'student') {
        const lookup = await lookupStudent(result.student.rollNo);
        refreshIdempotencyIfDirty();
        setStudent(lookup);
        setIdentificationMethod(elapsedMs > 400 ? 'RollNoTyped' : 'IdCardScan');
        setScanInfo(`Resolved student ${lookup.fullName} (${lookup.rollNo}).`);
      } else if (result.type === 'item') {
        if (result.item.tracking === 'Serialised') {
          const assets = await getItemAssets(labId, result.item.id);
          const availableAssets = assets.filter((asset) => asset.status === 'Available');
          if (availableAssets.length === 0) {
            setScanError(`No Available serialised units remain for ${result.item.name}.`);
          } else {
            setPendingSerialChoice({ item: result.item, assets: availableAssets });
            setScanInfo(
              `Select an available asset tag for ${result.item.name}, or scan its LS1:A: label.`,
            );
          }
        } else {
          addBulkItem(result.item);
          setScanInfo(`Added ${result.item.name} (${result.item.sku}) to basket.`);
        }
      } else if (result.type === 'asset') {
        addSerialisedAsset(result.assetUnit);
        setScanInfo(
          `Added serialised asset ${result.assetUnit.assetTag} (${result.assetUnit.itemName}).`,
        );
      } else if (result.type === 'location') {
        setScanInfo(
          `Location ${result.location.code} (${result.location.level}) scanned. Scan a student or item label next.`,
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

  const handleConfirmIssue = useCallback(async () => {
    if (!canConfirm || !student || !labId) {
      return;
    }

    const parsedDuration = durationMinutes.trim() ? Number(durationMinutes.trim()) : null;
    if (
      parsedDuration !== null &&
      (!Number.isInteger(parsedDuration) || parsedDuration <= 0)
    ) {
      setSubmitError('Duration must be a positive whole number of minutes.');
      return;
    }

    setSubmitError(null);
    setIsSubmitting(true);

    try {
      const result = await createHourlyIssue(
        labId,
        {
          studentId: student.id,
          courseId: courseId || null,
          identificationMethod,
          durationMinutes: parsedDuration,
          purpose: purpose.trim() || null,
          lines: basket.map((line) => ({
            itemId: line.itemId,
            qty: Number(line.qty.trim()),
            assetUnitId: line.assetUnitId,
          })),
        },
        idempotencyKey,
      );

      setStudent(null);
      setBasket([]);
      setCourseId('');
      setPurpose('');
      setDurationMinutes(String(defaultDuration));
      setScanError(null);
      setScanInfo(null);
      setPendingSerialChoice(null);
      setFocusedQtyIndex(0);
      hadFailedSubmitRef.current = false;
      setIdempotencyKey(createIdempotencyKey());
      setSuccessReceipt({
        reference: formatIssueRef(result.referenceNumber),
        dueAt: result.dueAt,
      });
      focusScanInput();
    } catch (error) {
      hadFailedSubmitRef.current = true;
      setSubmitError(formatIssueError(error));
    } finally {
      setIsSubmitting(false);
    }
  }, [
    canConfirm,
    student,
    labId,
    durationMinutes,
    courseId,
    identificationMethod,
    purpose,
    basket,
    idempotencyKey,
    defaultDuration,
    focusScanInput,
  ]);

  const bulkLines = useMemo(
    () => basket.filter((line) => line.tracking === 'Bulk'),
    [basket],
  );

  // Global keyboard shortcuts: F2 change quantity, F9 confirm, Esc clear
  useEffect(() => {
    const handleKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key === 'F2') {
        event.preventDefault();
        if (bulkLines.length === 0) {
          setScanError('Add a bulk item before editing quantity with F2.');
          focusScanInput();
          return;
        }
        const targetIndex = focusedQtyIndex % bulkLines.length;
        const targetLine = bulkLines[targetIndex];
        const input = qtyInputRefs.current.get(targetLine.key);
        if (input) {
          input.focus();
          input.select();
          setFocusedQtyIndex((targetIndex + 1) % bulkLines.length);
        }
      } else if (event.key === 'F9') {
        event.preventDefault();
        void handleConfirmIssue();
      } else if (event.key === 'Escape') {
        event.preventDefault();
        if (pendingSerialChoice) {
          setPendingSerialChoice(null);
          focusScanInput();
          return;
        }
        if (document.activeElement !== scanInputRef.current) {
          focusScanInput();
          return;
        }
        clearDesk();
      }
    };

    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [bulkLines, focusedQtyIndex, handleConfirmIssue, pendingSerialChoice, clearDesk, focusScanInput]);

  const handleQtyChange = (key: string, nextValue: string) => {
    refreshIdempotencyIfDirty();
    setSubmitError(null);
    setBasket((prev) =>
      prev.map((line) => (line.key === key ? { ...line, qty: nextValue } : line)),
    );
  };

  const handleQtyKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      focusScanInput();
    }
  };

  const handleRemoveLine = (key: string) => {
    refreshIdempotencyIfDirty();
    setSubmitError(null);
    setBasket((prev) => prev.filter((line) => line.key !== key));
    focusScanInput();
  };

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Counter Desk</h1>
        <p className="mt-2 text-sm text-slate-600">
          No active laboratory is assigned to your account.
        </p>
      </section>
    );
  }

  return (
    <section className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold text-slate-900">Counter Desk</h1>
          <p className="text-sm text-slate-600">
            Scan student ID and items for Hourly issue in {activeLab.name}.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2 text-xs text-slate-600">
          <span className="rounded-md bg-slate-100 px-2 py-1 font-mono">Enter</span>
          <span>Scan / Add</span>
          <span className="rounded-md bg-slate-100 px-2 py-1 font-mono">F2</span>
          <span>Edit Qty</span>
          <span className="rounded-md bg-slate-100 px-2 py-1 font-mono">F9</span>
          <span>Confirm</span>
          <span className="rounded-md bg-slate-100 px-2 py-1 font-mono">Esc</span>
          <span>Clear</span>
        </div>
      </div>

      {successReceipt && (
        <div
          role="status"
          aria-live="polite"
          className="rounded-xl border border-emerald-300 bg-emerald-50 px-5 py-4 flex flex-wrap items-center justify-between gap-3"
        >
          <div>
            <div className="text-sm font-semibold text-emerald-900">
              Issued{' '}
              <span className="font-mono text-base">{successReceipt.reference}</span>
            </div>
            <div className="text-xs text-emerald-800">
              Due {formatIstDateTime(successReceipt.dueAt)} · Basket cleared for next student.
            </div>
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
              data-testid="scan-input"
              type="text"
              autoFocus
              value={scanInput}
              onChange={(e) => {
                if (scanBurstStartRef.current === null && e.target.value.length > 0) {
                  scanBurstStartRef.current = Date.now();
                } else if (e.target.value.length === 0) {
                  scanBurstStartRef.current = null;
                }
                setScanInput(e.target.value);
              }}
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
            {isScanning ? 'Scanning...' : 'Scan / Add'}
          </button>
          <button
            type="button"
            onClick={clearDesk}
            className="rounded-lg border border-slate-300 bg-white px-4 py-2.5 text-sm font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
          >
            Clear (Esc)
          </button>
        </div>

        {scanError && (
          <div
            role="alert"
            className="rounded-lg border border-red-200 bg-red-50 px-3.5 py-2 text-sm text-red-800"
          >
            {scanError}
          </div>
        )}
        {scanInfo && !scanError && (
          <div className="text-xs text-slate-600">{scanInfo}</div>
        )}
      </form>

      {pendingSerialChoice && (
        <div
          role="region"
          aria-label={`Select serialised unit for ${pendingSerialChoice.item.name}`}
          className="rounded-xl border border-indigo-200 bg-indigo-50/70 p-4 space-y-2.5"
        >
          <div className="flex items-center justify-between gap-2">
            <div className="text-sm font-semibold text-indigo-950">
              Choose Available Unit for {pendingSerialChoice.item.name} (
              {pendingSerialChoice.item.sku})
            </div>
            <button
              type="button"
              onClick={() => {
                setPendingSerialChoice(null);
                focusScanInput();
              }}
              className="text-xs text-indigo-700 hover:underline cursor-pointer"
            >
              Dismiss
            </button>
          </div>
          <div className="flex flex-wrap gap-2">
            {pendingSerialChoice.assets.map((asset) => (
              <button
                key={asset.id}
                type="button"
                onClick={() => {
                  addSerialisedAsset(asset);
                  focusScanInput();
                }}
                className="rounded-lg border border-indigo-300 bg-white px-3 py-1.5 font-mono text-xs font-medium text-indigo-900 hover:bg-indigo-100 cursor-pointer"
              >
                {asset.assetTag}
                {asset.serialNo ? ` (${asset.serialNo})` : ''}
              </button>
            ))}
          </div>
        </div>
      )}

      <div className="grid grid-cols-1 lg:grid-cols-12 gap-5 items-start">
        <div className="lg:col-span-5 rounded-xl bg-white border border-slate-200 p-5 space-y-4">
          <div className="flex items-center justify-between gap-2">
            <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-500">
              Student Panel
            </h2>
            {student && (
              <span className="rounded-full bg-slate-100 px-2.5 py-0.5 text-xs font-medium text-slate-700">
                {student.rollNo}
              </span>
            )}
          </div>

          {!student ? (
            <p className="text-sm text-slate-500">
              Scan a student ID card barcode or type a 10-digit roll number to bind an issue.
            </p>
          ) : (
            <div className="space-y-4">
              <div className="space-y-1">
                <div className="text-lg font-semibold text-slate-900">{student.fullName}</div>
                <div className="text-sm text-slate-600">
                  {student.program} · Batch {student.batch}
                  {student.semester !== null ? ` · Sem ${student.semester}` : ''}
                </div>
                <div className="text-xs text-slate-500">{student.email}</div>
              </div>

              <label className="block text-xs">
                <span className="font-medium text-slate-600">Identification method</span>
                <select
                  aria-label="Identification method"
                  value={identificationMethod}
                  onChange={(e) => {
                    refreshIdempotencyIfDirty();
                    setIdentificationMethod(e.target.value as IdentificationMethod);
                  }}
                  className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
                >
                  <option value="IdCardScan">ID Card Scan (IdCardScan)</option>
                  <option value="RollNoTyped">Roll Number Typed (RollNoTyped)</option>
                </select>
              </label>

              {hasBlockingHold && (
                <div
                  role="alert"
                  aria-label="Student hold blocker"
                  className="rounded-xl border border-red-300 bg-red-50 p-3.5 space-y-1.5"
                >
                  <div className="text-sm font-semibold text-red-900">
                    Issue Blocked — Active Hold ({blockingHolds.length})
                  </div>
                  <ul className="space-y-1 text-xs text-red-800">
                    {blockingHolds.map((hold, idx) => (
                      <li key={`${hold.placedAt}-${idx}`}>
                        <span className="font-semibold">{formatHoldReason(hold.reason)}</span> ·{' '}
                        {hold.labId ? 'This lab' : 'All labs'} · Placed{' '}
                        {formatIstDateTime(hold.placedAt)}
                      </li>
                    ))}
                  </ul>
                </div>
              )}

              <div className="border-t border-slate-100 pt-3 space-y-2">
                <div className="text-xs font-semibold uppercase tracking-wider text-slate-500">
                  Open Issues ({student.openIssues.length})
                </div>
                {student.openIssues.length === 0 ? (
                  <p className="text-xs text-slate-500">No open issues.</p>
                ) : (
                  <ul className="space-y-1.5">
                    {student.openIssues.map((issue: StudentOpenIssue) => {
                      const countdown = formatDueCountdown(issue.dueAt, nowMs);
                      return (
                        <li
                          key={issue.id}
                          className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-xs flex items-center justify-between gap-2"
                        >
                          <div>
                            <div className="font-mono font-semibold text-slate-900">
                              {formatIssueRef(issue.referenceNumber)}
                            </div>
                            <div className="text-slate-600">
                              {formatIssueType(issue.type)} · {formatIssueStatus(issue.status)}
                            </div>
                          </div>
                          <div className="text-right">
                            <div
                              className={`font-medium ${
                                countdown.isOverdue ? 'text-red-700' : 'text-slate-700'
                              }`}
                            >
                              {countdown.label}
                            </div>
                            <div className="text-slate-500">{formatIstDateTime(issue.dueAt)}</div>
                          </div>
                        </li>
                      );
                    })}
                  </ul>
                )}
              </div>
            </div>
          )}
        </div>

        <div className="lg:col-span-7 rounded-xl bg-white border border-slate-200 p-5 space-y-4">
          <div className="flex items-center justify-between gap-2">
            <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-500">
              Issue Basket ({basket.length})
            </h2>
            <span className="rounded-full bg-indigo-50 px-2.5 py-0.5 text-xs font-medium text-indigo-700">
              Hourly Issue
            </span>
          </div>

          {submitError && (
            <div
              role="alert"
              aria-label="Issue submission error"
              className="rounded-xl border border-red-300 bg-red-50 px-4 py-3 text-sm text-red-900"
            >
              {submitError}
            </div>
          )}

          {basket.length === 0 ? (
            <div className="rounded-lg border border-dashed border-slate-200 p-6 text-center text-sm text-slate-500">
              Scan item labels (<span className="font-mono">LS1:I:...</span> or{' '}
              <span className="font-mono">LS1:A:...</span>) to build the basket.
            </div>
          ) : (
            <div className="overflow-x-auto rounded-xl border border-slate-200">
              <table className="min-w-full divide-y divide-slate-200 text-sm">
                <thead className="bg-slate-50 text-left text-xs font-semibold uppercase tracking-wider text-slate-500">
                  <tr>
                    <th className="px-3 py-2.5">Item</th>
                    <th className="px-3 py-2.5 text-right">Available</th>
                    <th className="px-3 py-2.5 text-right">Qty</th>
                    <th className="px-3 py-2.5 text-right">Action</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100 bg-white">
                  {basket.map((line) => {
                    const qtyValid =
                      line.tracking === 'Serialised' ||
                      isValidQuantity(line.qty, line.allowsFraction);
                    const qtyThousandths = parseQuantityThousandths(line.qty);
                    const availThousandths = parseQuantityThousandths(String(line.availableQty));
                    const exceedsVisibleAvail =
                      qtyThousandths !== null &&
                      availThousandths !== null &&
                      qtyThousandths > availThousandths;

                    return (
                      <tr key={line.key}>
                        <td className="px-3 py-2.5">
                          <div className="font-medium text-slate-900">{line.name}</div>
                          <div className="font-mono text-xs text-slate-500">
                            {line.sku}
                            {line.assetTag ? ` · Asset ${line.assetTag}` : ''}
                          </div>
                        </td>
                        <td className="px-3 py-2.5 text-right font-mono text-xs text-slate-600 whitespace-nowrap">
                          {formatApiQuantity(line.availableQty)} {line.unitCode}
                        </td>
                        <td className="px-3 py-2.5 text-right">
                          {line.tracking === 'Serialised' ? (
                            <span className="font-mono text-xs font-medium text-slate-900">
                              1 pcs
                            </span>
                          ) : (
                            <div className="inline-flex flex-col items-end gap-0.5">
                              <div className="flex items-center gap-1.5">
                                <input
                                  ref={(el) => {
                                    if (el) {
                                      qtyInputRefs.current.set(line.key, el);
                                    } else {
                                      qtyInputRefs.current.delete(line.key);
                                    }
                                  }}
                                  type="text"
                                  inputMode="decimal"
                                  aria-label={`Quantity for ${line.name}`}
                                  value={line.qty}
                                  onChange={(e) => handleQtyChange(line.key, e.target.value)}
                                  onKeyDown={handleQtyKeyDown}
                                  className={`w-24 rounded-lg border px-2.5 py-1 text-right font-mono text-sm focus:outline-none focus:ring-2 ${
                                    qtyValid
                                      ? 'border-slate-300 focus:ring-indigo-500'
                                      : 'border-red-400 focus:ring-red-500'
                                  }`}
                                />
                                <span className="text-xs text-slate-500">{line.unitCode}</span>
                              </div>
                              {!qtyValid && (
                                <span className="text-[11px] text-red-700">
                                  {line.allowsFraction
                                    ? 'Positive decimal (max 3 places)'
                                    : 'Whole number required'}
                                </span>
                              )}
                              {qtyValid && exceedsVisibleAvail && (
                                <span className="text-[11px] text-amber-700">
                                  Exceeds available stock
                                </span>
                              )}
                            </div>
                          )}
                        </td>
                        <td className="px-3 py-2.5 text-right">
                          <button
                            type="button"
                            onClick={() => handleRemoveLine(line.key)}
                            className="rounded-lg border border-slate-200 px-2.5 py-1 text-xs text-slate-600 hover:bg-slate-100 cursor-pointer"
                          >
                            Remove
                          </button>
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}

          <div className="grid grid-cols-1 sm:grid-cols-3 gap-3 border-t border-slate-100 pt-4">
            <label className="block text-sm">
              <span className="text-xs font-medium text-slate-600">Course (optional)</span>
              <select
                aria-label="Course"
                value={courseId}
                onChange={(e) => {
                  refreshIdempotencyIfDirty();
                  setCourseId(e.target.value);
                }}
                className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              >
                <option value="">No course</option>
                {activeMappedCourses.map((mapping) => (
                  <option key={mapping.courseId} value={mapping.courseId}>
                    {mapping.courseCode ? `${mapping.courseCode} — ` : ''}
                    {mapping.courseName ?? mapping.courseId}
                  </option>
                ))}
              </select>
            </label>

            <label className="block text-sm">
              <span className="text-xs font-medium text-slate-600">Duration (minutes)</span>
              <input
                type="number"
                min={1}
                step={1}
                aria-label="Duration minutes"
                value={durationMinutes}
                onChange={(e) => {
                  refreshIdempotencyIfDirty();
                  setDurationMinutes(e.target.value);
                }}
                className="mt-1 block w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>

            <label className="block text-sm">
              <span className="text-xs font-medium text-slate-600">Purpose (optional)</span>
              <input
                type="text"
                aria-label="Purpose"
                value={purpose}
                onChange={(e) => {
                  refreshIdempotencyIfDirty();
                  setPurpose(e.target.value);
                }}
                placeholder="Lab session"
                className="mt-1 block w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>
          </div>

          <div className="flex items-center justify-end gap-3 pt-2">
            <button
              type="button"
              onClick={() => void handleConfirmIssue()}
              disabled={!canConfirm}
              className="rounded-lg bg-indigo-600 px-5 py-2.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              {isSubmitting ? 'Issuing...' : 'Confirm Issue (F9)'}
            </button>
          </div>
        </div>
      </div>
    </section>
  );
}

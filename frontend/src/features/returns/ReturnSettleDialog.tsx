import { FormEvent, useEffect, useRef, useState } from 'react';
import { createIdempotencyKey } from '../../api/client';
import { returnIssueLine } from '../../api/inventory';
import { ApiError, LabIssue, LabIssueLine, LineResult } from '../../api/types';
import {
  computeLineOutstanding,
  formatApiQuantity,
  formatDisplayQuantity,
  isValidNonNegativeQuantity,
  isValidQuantity,
  parseQuantityThousandths,
  subtractQuantities,
} from '../../lib/decimal';
import { formatIstDateTime } from '../../lib/time';

export interface ReturnTarget {
  issue: LabIssue;
  line: LabIssueLine;
}

interface ReturnSettleDialogProps {
  target: ReturnTarget | null;
  onClose: () => void;
  onSuccess: (target: ReturnTarget, result: LineResult) => void;
}

function formatIssueRef(referenceNumber: number): string {
  return `ISS-${String(referenceNumber).padStart(6, '0')}`;
}

export function ReturnSettleDialog({ target, onClose, onSuccess }: ReturnSettleDialogProps) {
  const inputRef = useRef<HTMLInputElement | null>(null);
  const hadFailedSubmitRef = useRef(false);

  const [qtyInput, setQtyInput] = useState('');
  const [idempotencyKey, setIdempotencyKey] = useState(() => createIdempotencyKey());
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  useEffect(() => {
    if (!target) {
      return;
    }
    const { line } = target;
    const outstanding = computeLineOutstanding(
      line.quantityIssued,
      line.quantityReturned,
      line.quantityConsumed,
      line.quantityIncident,
    );
    const outThousandths = parseQuantityThousandths(outstanding) ?? 0;

    setErrorMessage(null);
    setIsSubmitting(false);
    hadFailedSubmitRef.current = false;
    setIdempotencyKey(createIdempotencyKey());

    if (line.kind === 'Returnable' && line.tracking === 'Bulk') {
      setQtyInput(String(Math.floor(outThousandths / 1000)));
    } else {
      setQtyInput('');
    }

    if (line.tracking !== 'Serialised') {
      window.requestAnimationFrame(() => {
        inputRef.current?.focus();
        inputRef.current?.select();
      });
    }
  }, [target]);

  if (!target) {
    return null;
  }

  const { issue, line } = target;
  const isConsumable = line.kind === 'Consumable';
  const isSerialised = line.tracking === 'Serialised';
  const outstanding = computeLineOutstanding(
    line.quantityIssued,
    line.quantityReturned,
    line.quantityConsumed,
    line.quantityIncident,
  );
  const outThousandths = parseQuantityThousandths(outstanding) ?? 0;
  const incidentThousandths = parseQuantityThousandths(String(line.quantityIncident)) ?? 0;

  let qtyValid = false;
  let qtyExceedsOutstanding = false;
  let previewReturned: string | null = null;
  let previewConsumed: string | null = null;
  let previewRemaining: string | null = null;

  if (!isSerialised) {
    const trimmed = qtyInput.trim();
    const formatValid = isConsumable
      ? isValidNonNegativeQuantity(trimmed, line.allowsFraction)
      : isValidQuantity(trimmed, false);
    const enteredThousandths = parseQuantityThousandths(trimmed);
    if (enteredThousandths !== null && enteredThousandths > outThousandths) {
      qtyExceedsOutstanding = true;
    }
    qtyValid = formatValid && enteredThousandths !== null && enteredThousandths <= outThousandths;
    if (qtyValid) {
      previewReturned = formatDisplayQuantity(trimmed);
      if (isConsumable) {
        previewConsumed = subtractQuantities(outstanding, trimmed);
      } else {
        previewRemaining = subtractQuantities(outstanding, trimmed);
      }
    }
  }

  const submitReturn = async (qtyReturned: number) => {
    if (isSubmitting) {
      return;
    }
    setErrorMessage(null);
    setIsSubmitting(true);
    try {
      const result = await returnIssueLine(line.id, { qtyReturned }, idempotencyKey);
      onSuccess(target, result);
    } catch (error) {
      hadFailedSubmitRef.current = true;
      setErrorMessage(
        error instanceof ApiError
          ? error.message
          : error instanceof Error
            ? error.message
            : 'Failed to process return.',
      );
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleFormSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (!qtyValid || isSubmitting) {
      return;
    }
    void submitReturn(Number(qtyInput.trim()));
  };

  const handleQtyChange = (nextValue: string) => {
    if (hadFailedSubmitRef.current) {
      hadFailedSubmitRef.current = false;
      setIdempotencyKey(createIdempotencyKey());
    }
    setErrorMessage(null);
    setQtyInput(nextValue);
  };

  const dialogTitle = isSerialised
    ? `Return serialised asset ${line.assetTag ?? line.itemName}`
    : isConsumable
      ? `Settle consumable ${line.itemName}`
      : `Return ${line.itemName}`;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/50 p-4">
      <div
        role="dialog"
        aria-modal="true"
        aria-label={dialogTitle}
        className="w-full max-w-lg rounded-2xl bg-white border border-slate-200 shadow-xl p-6 space-y-4"
      >
        <div className="flex items-start justify-between gap-4">
          <div>
            <h2 className="text-lg font-semibold text-slate-900">{dialogTitle}</h2>
            <p className="text-xs text-slate-600 mt-0.5">
              <span className="font-mono">{formatIssueRef(issue.referenceNumber)}</span> ·{' '}
              {issue.studentFullName} ({issue.studentRollNo})
              {issue.dueAt ? ` · Due ${formatIstDateTime(issue.dueAt)}` : ''}
            </p>
          </div>
          <button
            type="button"
            onClick={onClose}
            disabled={isSubmitting}
            className="rounded-lg border border-slate-200 px-2.5 py-1 text-xs font-medium text-slate-600 hover:bg-slate-50 cursor-pointer"
          >
            Close
          </button>
        </div>

        <dl className="grid grid-cols-3 gap-3 rounded-xl bg-slate-50 border border-slate-200 p-3.5 text-xs">
          <div>
            <dt className="text-slate-500">Issued</dt>
            <dd className="mt-0.5 font-mono font-semibold text-slate-900">
              {formatApiQuantity(line.quantityIssued)} {line.unitCode}
            </dd>
          </div>
          <div>
            <dt className="text-slate-500">Already returned</dt>
            <dd className="mt-0.5 font-mono font-semibold text-slate-900">
              {formatApiQuantity(line.quantityReturned)} {line.unitCode}
            </dd>
          </div>
          <div>
            <dt className="text-slate-500">Outstanding</dt>
            <dd className="mt-0.5 font-mono font-semibold text-indigo-700">
              {outstanding} {line.unitCode}
            </dd>
          </div>
          {incidentThousandths > 0 && (
            <div className="col-span-3 border-t border-slate-200 pt-2 text-amber-800">
              <dt className="inline font-medium">Reported incident qty: </dt>
              <dd className="inline font-mono">
                {formatApiQuantity(line.quantityIncident)} {line.unitCode}
              </dd>
            </div>
          )}
        </dl>

        {errorMessage && (
          <div
            role="alert"
            className="rounded-lg border border-red-200 bg-red-50 px-3.5 py-2.5 text-sm text-red-800"
          >
            {errorMessage}
          </div>
        )}

        {isSerialised ? (
          <div className="space-y-4">
            <div className="rounded-xl border border-slate-200 bg-slate-50 px-4 py-3 text-sm text-slate-700">
              <div className="font-medium text-slate-900">{line.itemName}</div>
              <div className="mt-0.5 font-mono text-xs text-slate-600">
                SKU {line.itemSku} · Asset {line.assetTag}
              </div>
              <div data-testid="serialised-preview" className="mt-2 text-xs text-emerald-800">
                1.000 {line.unitCode} will go back on the shelf; asset {line.assetTag} will return to
                Available.
              </div>
            </div>

            <div className="space-y-2.5">
              <button
                type="button"
                disabled={isSubmitting}
                onClick={() => void submitReturn(1)}
                className="w-full rounded-lg bg-emerald-600 px-4 py-2.5 text-sm font-medium text-white hover:bg-emerald-700 disabled:opacity-50 cursor-pointer"
              >
                {isSubmitting ? 'Processing...' : 'Returned intact'}
              </button>

              <div className="rounded-xl border border-slate-200 bg-slate-50 p-3 space-y-1.5">
                <button
                  type="button"
                  disabled
                  aria-disabled="true"
                  className="w-full rounded-lg border border-slate-300 bg-slate-100 px-4 py-2 text-sm font-medium text-slate-400 cursor-not-allowed"
                >
                  Report damage / lost
                </button>
                <p className="text-xs text-slate-500 text-center">
                  Incident reporting arrives in a later update
                </p>
              </div>
            </div>
          </div>
        ) : (
          <form onSubmit={handleFormSubmit} className="space-y-4">
            <label className="block text-sm">
              <span className="font-medium text-slate-700">
                {isConsumable
                  ? `Measured quantity returned now (${line.unitCode})`
                  : `Quantity returned now (${line.unitCode}, whole numbers only)`}
              </span>
              <input
                ref={inputRef}
                type="text"
                inputMode="decimal"
                aria-label="Quantity returned now"
                value={qtyInput}
                onChange={(e) => handleQtyChange(e.target.value)}
                placeholder={isConsumable ? `0 to ${outstanding}` : '1'}
                className="mt-1.5 block w-full rounded-lg border border-slate-300 px-3.5 py-2 font-mono text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>

            {qtyInput.trim() !== '' && !qtyValid && (
              <p className="text-xs text-red-700">
                {qtyExceedsOutstanding
                  ? `Quantity cannot exceed outstanding (${outstanding} ${line.unitCode}).`
                  : isConsumable
                    ? line.allowsFraction
                      ? 'Enter a non-negative number with up to 3 decimal places.'
                      : 'This unit requires a whole number (0 or greater).'
                    : 'Returnable items accept positive whole numbers only.'}
              </p>
            )}

            {isConsumable && (
              <div className="rounded-lg border border-amber-300 bg-amber-50 px-3.5 py-2.5 text-xs text-amber-900">
                Warning: settlement closes this line immediately. Any unreturned quantity is
                recorded as consumed.
              </div>
            )}

            {qtyValid && previewReturned !== null && (
              <div
                data-testid={isConsumable ? 'settlement-preview' : 'return-preview'}
                className="rounded-lg border border-indigo-200 bg-indigo-50 px-3.5 py-2.5 text-sm font-medium text-indigo-950"
              >
                {isConsumable && previewConsumed !== null
                  ? `${previewReturned} ${line.unitCode} will go back on the shelf, ${previewConsumed} ${line.unitCode} will be recorded as consumed`
                  : previewRemaining === '0.000'
                    ? `${previewReturned} ${line.unitCode} will go back on the shelf and close the line`
                    : `${previewReturned} ${line.unitCode} will go back on the shelf, ${previewRemaining} ${line.unitCode} will remain out`}
              </div>
            )}

            <div className="flex items-center justify-end gap-2.5 pt-2">
              <button
                type="button"
                onClick={onClose}
                disabled={isSubmitting}
                className="rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
              >
                Cancel
              </button>
              <button
                type="submit"
                disabled={!qtyValid || isSubmitting}
                className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
              >
                {isSubmitting
                  ? 'Saving...'
                  : isConsumable
                    ? 'Confirm Settlement'
                    : 'Confirm Return'}
              </button>
            </div>
          </form>
        )}
      </div>
    </div>
  );
}

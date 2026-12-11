import type { StocktakeDraftRequest } from '../api/endpoints';
import type { ScanResult } from '../api/types';
import { isValidNonNegativeQuantity } from './decimal';

/**
 * Shelf audit queue. Counts are kept as raw label codes so the audit works with
 * no network: codes are resolved through /api/labs/{lab}/scan only at upload,
 * and the upload creates a stocktake *draft*. Nothing changes stock until an
 * Incharge applies the draft on the web.
 */
export interface AuditQueue {
  version: 1;
  labId: string;
  /** Created when the audit starts and reused for every upload attempt. */
  idempotencyKey: string;
  startedAt: string;
  locationCode: string | null;
  /** LS1:I:<sku> codes with the counted quantity (bulk) or null (serialised: counted by unit scans). */
  items: Array<{ code: string; counted: string | null }>;
  /** LS1:A:<tag> codes, one per unit seen on the shelf. */
  assets: string[];
  notes: string;
}

export type LabelKind = 'item' | 'asset' | 'location' | 'other';

export function labelKind(code: string): LabelKind {
  if (code.startsWith('LS1:I:')) return 'item';
  if (code.startsWith('LS1:A:')) return 'asset';
  if (code.startsWith('LS1:L:')) return 'location';
  return 'other';
}

export function newAudit(labId: string, idempotencyKey: string, now: Date): AuditQueue {
  return {
    version: 1,
    labId,
    idempotencyKey,
    startedAt: now.toISOString(),
    locationCode: null,
    items: [],
    assets: [],
    notes: '',
  };
}

export type AuditScan = { queue: AuditQueue; message: string; needsCount?: string };

/** Adds a scanned code to the queue. Bulk item scans ask for a count (needsCount). */
export function scanIntoAudit(queue: AuditQueue, code: string): AuditScan {
  switch (labelKind(code)) {
    case 'location':
      return { queue: { ...queue, locationCode: code.slice('LS1:L:'.length) }, message: `Shelf ${code.slice(6)}` };
    case 'asset':
      if (queue.assets.includes(code)) {
        return { queue, message: `${code.slice(6)} already counted` };
      }
      return { queue: { ...queue, assets: [...queue.assets, code] }, message: `Counted ${code.slice(6)}` };
    case 'item':
      if (queue.items.some((entry) => entry.code === code)) {
        return { queue, message: `${code.slice(6)} already listed`, needsCount: code };
      }
      return {
        queue: { ...queue, items: [...queue.items, { code, counted: null }] },
        message: `Listed ${code.slice(6)}`,
        needsCount: code,
      };
    default:
      return { queue, message: 'Not a LabSoft label' };
  }
}

export function setCount(queue: AuditQueue, code: string, counted: string | null): AuditQueue {
  return { ...queue, items: queue.items.map((entry) => (entry.code === code ? { ...entry, counted } : entry)) };
}

export function removeCode(queue: AuditQueue, code: string): AuditQueue {
  return {
    ...queue,
    items: queue.items.filter((entry) => entry.code !== code),
    assets: queue.assets.filter((asset) => asset !== code),
  };
}

export function isEmpty(queue: AuditQueue): boolean {
  return queue.items.length === 0 && queue.assets.length === 0;
}

export class AuditUploadError extends Error {
  constructor(readonly problems: string[]) {
    super(problems.join('\n'));
    this.name = 'AuditUploadError';
  }
}

/**
 * Resolves every queued code and builds the stocktake draft body.
 * - Bulk item: countedQty from the entered count (required).
 * - Serialised item: assetUnitIds = units scanned for that item (an empty list means none found).
 * - A unit scanned without its item label still counts for its item.
 */
export async function buildStocktakeDraft(
  queue: AuditQueue,
  resolve: (code: string) => Promise<ScanResult>,
): Promise<StocktakeDraftRequest> {
  const problems: string[] = [];
  let locationId: string | null = null;
  if (queue.locationCode) {
    const result = await resolve(`LS1:L:${queue.locationCode}`);
    if (result.type === 'location') locationId = result.location.id;
    else problems.push(`Shelf ${queue.locationCode} is not a location label.`);
  }

  const bulk = new Map<string, number>();
  const serialised = new Map<string, string[]>();
  for (const entry of queue.items) {
    const result = await resolve(entry.code);
    if (result.type !== 'item') {
      problems.push(`${entry.code.slice(6)} is not an item label.`);
      continue;
    }
    const item = result.item;
    if (item.tracking === 'Serialised') {
      if (!serialised.has(item.id)) serialised.set(item.id, []);
      continue;
    }
    if (entry.counted === null || !isValidNonNegativeQuantity(entry.counted, true)) {
      problems.push(`Enter the count for ${item.name}.`);
      continue;
    }
    bulk.set(item.id, Number(entry.counted));
  }

  for (const code of queue.assets) {
    const result = await resolve(code);
    if (result.type !== 'asset') {
      problems.push(`${code.slice(6)} is not a unit label.`);
      continue;
    }
    const list = serialised.get(result.assetUnit.itemId) ?? [];
    list.push(result.assetUnit.id);
    serialised.set(result.assetUnit.itemId, list);
  }

  if (problems.length > 0) {
    throw new AuditUploadError(problems);
  }
  if (bulk.size === 0 && serialised.size === 0) {
    throw new AuditUploadError(['Nothing to upload: scan the shelf first.']);
  }

  return {
    locationId,
    notes: queue.notes.trim() ? queue.notes.trim() : `Shelf audit from the mobile app, started ${queue.startedAt}`,
    lines: [
      ...[...bulk].map(([itemId, countedQty]) => ({ itemId, countedQty, assetUnitIds: null })),
      ...[...serialised].map(([itemId, assetUnitIds]) => ({ itemId, countedQty: null, assetUnitIds })),
    ],
  };
}

import type { ScanResult } from '../api/types';
import { AuditUploadError, buildStocktakeDraft, newAudit, removeCode, scanIntoAudit, setCount } from './audit';

const start = () => newAudit('lab-1', 'key-1', new Date('2026-12-10T10:00:00Z'));

const catalogue: Record<string, ScanResult> = {
  'LS1:L:A1-S2': { type: 'location', location: { id: 'loc-1', labId: 'lab-1', level: 'Shelf', parentId: null, code: 'A1-S2', description: null, children: [] } },
  'LS1:I:RES-10K': { type: 'item', item: { id: 'item-res', sku: 'RES-10K', name: 'Resistor', tracking: 'Bulk' } as never },
  'LS1:I:DSO': { type: 'item', item: { id: 'item-dso', sku: 'DSO', name: 'Oscilloscope', tracking: 'Serialised' } as never },
  'LS1:A:DSO-1': { type: 'asset', assetUnit: { id: 'unit-1', itemId: 'item-dso', assetTag: 'DSO-1' } as never },
  'LS1:A:DSO-2': { type: 'asset', assetUnit: { id: 'unit-2', itemId: 'item-dso', assetTag: 'DSO-2' } as never },
};
const resolve = async (code: string) => {
  const hit = catalogue[code];
  if (!hit) throw new Error(`404 ${code}`);
  return hit;
};

describe('shelf audit queue (offline)', () => {
  it('records shelf, items and units from raw codes without any network', () => {
    let q = start();
    q = scanIntoAudit(q, 'LS1:L:A1-S2').queue;
    const itemScan = scanIntoAudit(q, 'LS1:I:RES-10K');
    expect(itemScan.needsCount).toBe('LS1:I:RES-10K');
    q = setCount(itemScan.queue, 'LS1:I:RES-10K', '42');
    q = scanIntoAudit(q, 'LS1:A:DSO-1').queue;
    expect(q).toMatchObject({ locationCode: 'A1-S2', items: [{ code: 'LS1:I:RES-10K', counted: '42' }], assets: ['LS1:A:DSO-1'] });
  });

  it('counts a unit once however often it is scanned, and ignores foreign codes', () => {
    let q = scanIntoAudit(start(), 'LS1:A:DSO-1').queue;
    const again = scanIntoAudit(q, 'LS1:A:DSO-1');
    expect(again.queue.assets).toEqual(['LS1:A:DSO-1']);
    expect(scanIntoAudit(q, 'https://example.com').queue).toBe(q);
    q = removeCode(q, 'LS1:A:DSO-1');
    expect(q.assets).toEqual([]);
  });

  it('keeps the idempotency key from the start of the audit', () => {
    const q = scanIntoAudit(start(), 'LS1:I:RES-10K').queue;
    expect(q.idempotencyKey).toBe('key-1');
  });
});

describe('buildStocktakeDraft', () => {
  it('resolves codes into a stocktake draft: bulk counts and serialised unit lists', async () => {
    let q = start();
    for (const code of ['LS1:L:A1-S2', 'LS1:I:RES-10K', 'LS1:I:DSO', 'LS1:A:DSO-1', 'LS1:A:DSO-2']) q = scanIntoAudit(q, code).queue;
    q = setCount(q, 'LS1:I:RES-10K', '42.5');
    const body = await buildStocktakeDraft(q, resolve);
    expect(body.locationId).toBe('loc-1');
    expect(body.lines).toEqual([
      { itemId: 'item-res', countedQty: 42.5, assetUnitIds: null },
      { itemId: 'item-dso', countedQty: null, assetUnitIds: ['unit-1', 'unit-2'] },
    ]);
    expect(body.notes).toContain('2026-12-10T10:00:00.000Z');
  });

  it('a serialised item label with no units scanned means zero units on the shelf', async () => {
    const q = scanIntoAudit(start(), 'LS1:I:DSO').queue;
    const body = await buildStocktakeDraft(q, resolve);
    expect(body.lines).toEqual([{ itemId: 'item-dso', countedQty: null, assetUnitIds: [] }]);
  });

  it('refuses to upload a bulk item without a count', async () => {
    const q = scanIntoAudit(start(), 'LS1:I:RES-10K').queue;
    await expect(buildStocktakeDraft(q, resolve)).rejects.toBeInstanceOf(AuditUploadError);
  });

  it('refuses an empty audit', async () => {
    await expect(buildStocktakeDraft(start(), resolve)).rejects.toThrow(/Nothing to upload/);
  });
});

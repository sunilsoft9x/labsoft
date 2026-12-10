import { FormEvent, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  applyStocktake,
  cancelStocktake,
  createStocktake,
  getStocktake,
  listStocktakes,
} from '../../api/governance';
import { getItemAssets, listItems, listLocations, scanCode } from '../../api/inventory';
import {
  ApiError,
  AssetUnit,
  Item,
  StocktakeApplyResult,
  StocktakeDetail,
  StocktakeSummary,
} from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { getApprovalCapability, hasLabPermission } from '../../auth/permissions';
import { formatApiQuantity } from '../../lib/decimal';
import { formatIstDateTime } from '../../lib/time';
import { flattenLocations } from '../storage/locationTree';

function getErr(err: unknown, fallback: string): string {
  if (err instanceof ApiError) return err.message;
  if (err instanceof Error) return err.message;
  return fallback;
}

export function StocktakePage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();
  const labId = activeLab?.id ?? '';

  const [statusFilter, setStatusFilter] = useState<string>('');
  const [selectedLocationId, setSelectedLocationId] = useState<string>('');
  const [notes, setNotes] = useState('');
  const [countedBulk, setCountedBulk] = useState<Record<string, string>>({});
  const [includedItems, setIncludedItems] = useState<Record<string, boolean>>({});
  const [countedAssets, setCountedAssets] = useState<Record<string, string[]>>({});
  const [assetsByItem, setAssetsByItem] = useState<Record<string, AssetUnit[]>>({});
  const [assetScanInput, setAssetScanInput] = useState('');

  const [selectedStocktakeId, setSelectedStocktakeId] = useState<string | null>(null);
  const [applyReason, setApplyReason] = useState('');
  const [applyResult, setApplyResult] = useState<StocktakeApplyResult | null>(null);
  const [banner, setBanner] = useState<{ kind: 'success' | 'error'; message: string } | null>(null);

  const canCount = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'audit.stocktake', ['full']),
  );
  const canEditItems = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'items.edit', ['full']),
  );
  const incidentApproveCap = getApprovalCapability(me, activeLab, 'incident.approve');
  const canApply = canEditItems && incidentApproveCap.allowed;

  const locationsQuery = useQuery({
    queryKey: ['lab-locations', labId],
    queryFn: () => listLocations(labId),
    enabled: Boolean(labId),
  });

  const itemsQuery = useQuery({
    queryKey: ['lab-items', labId, 'stocktake', selectedLocationId],
    queryFn: () => listItems(labId, { locationId: selectedLocationId || undefined }),
    enabled: Boolean(labId),
  });

  const stocktakesQuery = useQuery({
    queryKey: ['lab-stocktakes', labId, statusFilter],
    queryFn: () => listStocktakes(labId, statusFilter || undefined),
    enabled: Boolean(labId),
  });

  const detailQuery = useQuery({
    queryKey: ['stocktake-detail', selectedStocktakeId],
    queryFn: () => getStocktake(selectedStocktakeId!),
    enabled: Boolean(selectedStocktakeId),
  });

  const flatLocations = useMemo(
    () => flattenLocations(locationsQuery.data ?? []),
    [locationsQuery.data],
  );

  const loadAssetsForItem = async (itemId: string) => {
    if (assetsByItem[itemId]) return;
    const assets = await getItemAssets(labId, itemId);
    setAssetsByItem((prev) => ({ ...prev, [itemId]: assets }));
  };

  const toggleItemIncluded = async (item: Item, next: boolean) => {
    setIncludedItems((prev) => ({ ...prev, [item.id]: next }));
    if (next) {
      if (item.tracking === 'Bulk' && countedBulk[item.id] === undefined) {
        setCountedBulk((prev) => ({ ...prev, [item.id]: formatApiQuantity(item.availableQty) }));
      }
      if (item.tracking === 'Serialised') {
        await loadAssetsForItem(item.id);
      }
    }
  };

  const handleScanAsset = async (e: FormEvent) => {
    e.preventDefault();
    const code = assetScanInput.trim();
    if (!code || !labId) return;
    setAssetScanInput('');
    try {
      const result = await scanCode(labId, code);
      if (result.type !== 'asset') {
        setBanner({ kind: 'error', message: 'Scan an asset label (LS1:A:...) for serialised stocktake.' });
        return;
      }
      const asset = result.assetUnit;
      await loadAssetsForItem(asset.itemId);
      setIncludedItems((prev) => ({ ...prev, [asset.itemId]: true }));
      setCountedAssets((prev) => {
        const existing = prev[asset.itemId] ?? [];
        if (existing.includes(asset.id)) return prev;
        return { ...prev, [asset.itemId]: [...existing, asset.id] };
      });
      setBanner({ kind: 'success', message: `Added scanned asset ${asset.assetTag} to count.` });
    } catch (err) {
      setBanner({ kind: 'error', message: getErr(err, 'Asset scan failed.') });
    }
  };

  const createMutation = useMutation({
    mutationFn: async () => {
      const items = itemsQuery.data ?? [];
      const lines = items
        .filter((item) => includedItems[item.id])
        .map((item) =>
          item.tracking === 'Serialised'
            ? { itemId: item.id, assetUnitIds: countedAssets[item.id] ?? [] }
            : { itemId: item.id, countedQty: Number(countedBulk[item.id] ?? 0) },
        );
      if (lines.length === 0) {
        throw new Error('Select and count at least one item before saving a stocktake draft.');
      }
      return createStocktake(labId, {
        locationId: selectedLocationId || null,
        notes: notes.trim() || null,
        lines,
      });
    },
    onSuccess: async (detail) => {
      setNotes('');
      setIncludedItems({});
      setCountedBulk({});
      setCountedAssets({});
      setApplyResult(null);
      setSelectedStocktakeId(detail.stocktake.id);
      setBanner({ kind: 'success', message: 'Stocktake draft saved for Incharge review.' });
      await queryClient.invalidateQueries({ queryKey: ['lab-stocktakes', labId] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to save stocktake draft.') }),
  });

  const applyMutation = useMutation({
    mutationFn: () => applyStocktake(selectedStocktakeId!, applyReason.trim()),
    onSuccess: async (res) => {
      setApplyResult(res);
      setApplyReason('');
      setBanner({ kind: 'success', message: 'Stocktake applied through the stock ledger.' });
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['lab-stocktakes', labId] }),
        queryClient.invalidateQueries({ queryKey: ['stocktake-detail', selectedStocktakeId] }),
        queryClient.invalidateQueries({ queryKey: ['lab-items', labId] }),
      ]);
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to apply stocktake.') }),
  });

  const cancelMutation = useMutation({
    mutationFn: (id: string) => cancelStocktake(id),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Stocktake draft cancelled.' });
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['lab-stocktakes', labId] }),
        queryClient.invalidateQueries({ queryKey: ['stocktake-detail', selectedStocktakeId] }),
      ]);
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to cancel stocktake.') }),
  });

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Stocktake</h1>
        <p className="mt-2 text-sm text-slate-600">Select an active laboratory to perform shelf audits.</p>
      </section>
    );
  }

  const items: Item[] = itemsQuery.data ?? [];
  const stocktakes: StocktakeSummary[] = stocktakesQuery.data ?? [];
  const detail: StocktakeDetail | undefined = detailQuery.data;

  return (
    <section className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Stocktake (Shelf Audit)</h1>
        <p className="text-sm text-slate-600">
          Record physical shelf counts by location and apply reconciled adjustments for {activeLab.name}.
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

      {/* New Count Form */}
      {canCount && (
        <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
          <div className="flex flex-wrap items-end justify-between gap-4">
            <div>
              <h2 className="text-lg font-semibold text-slate-900">Record New Shelf Count</h2>
              <p className="text-xs text-slate-500">
                Include the items counted on the shelf; serialised items require scanned/selected asset units.
              </p>
            </div>

            <div className="flex flex-wrap items-center gap-3">
              <label className="text-xs">
                <span className="text-slate-500 block">Location scope</span>
                <select
                  aria-label="Stocktake location"
                  value={selectedLocationId}
                  onChange={(e) => setSelectedLocationId(e.target.value)}
                  className="mt-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
                >
                  <option value="">Whole laboratory</option>
                  {flatLocations.map((loc) => (
                    <option key={loc.id} value={loc.id}>
                      {loc.path}
                    </option>
                  ))}
                </select>
              </label>

              <label className="text-xs">
                <span className="text-slate-500 block">Count notes</span>
                <input
                  type="text"
                  aria-label="Count notes"
                  placeholder="Optional notes"
                  value={notes}
                  onChange={(e) => setNotes(e.target.value)}
                  className="mt-1 rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                />
              </label>
            </div>
          </div>

          <form onSubmit={handleScanAsset} className="flex flex-wrap items-center gap-2">
            <input
              type="text"
              aria-label="Scan asset tag for stocktake"
              placeholder="Scan asset barcode (LS1:A:...)"
              value={assetScanInput}
              onChange={(e) => setAssetScanInput(e.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm w-64"
            />
            <button
              type="submit"
              className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
            >
              Add scanned asset
            </button>
          </form>

          {items.length === 0 ? (
            <p className="text-sm text-slate-500">No active items found in this location.</p>
          ) : (
            <div className="overflow-x-auto border border-slate-200 rounded-lg">
              <table className="w-full text-sm text-left">
                <thead className="bg-slate-50 text-xs uppercase text-slate-500">
                  <tr>
                    <th className="py-2 px-3">Include</th>
                    <th className="py-2 px-3">SKU</th>
                    <th className="py-2 px-3">Item</th>
                    <th className="py-2 px-3">Tracking</th>
                    <th className="py-2 px-3">Available</th>
                    <th className="py-2 px-3">Counted</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {items.map((item) => {
                    const checked = Boolean(includedItems[item.id]);
                    const itemAssets = assetsByItem[item.id] ?? [];
                    const selectedAssetIds = countedAssets[item.id] ?? [];
                    return (
                      <tr key={item.id}>
                        <td className="py-2 px-3">
                          <input
                            type="checkbox"
                            aria-label={`Include ${item.sku}`}
                            checked={checked}
                            onChange={(e) => void toggleItemIncluded(item, e.target.checked)}
                          />
                        </td>
                        <td className="py-2 px-3 font-mono text-xs">{item.sku}</td>
                        <td className="py-2 px-3 font-medium text-slate-900">{item.name}</td>
                        <td className="py-2 px-3 text-xs text-slate-600">{item.tracking}</td>
                        <td className="py-2 px-3">
                          {formatApiQuantity(item.availableQty)} {item.unitCode}
                        </td>
                        <td className="py-2 px-3">
                          {item.tracking === 'Bulk' ? (
                            <input
                              type="number"
                              step="any"
                              min="0"
                              aria-label={`Counted qty for ${item.sku}`}
                              value={countedBulk[item.id] ?? ''}
                              onChange={(e) => {
                                setIncludedItems((prev) => ({ ...prev, [item.id]: true }));
                                setCountedBulk((prev) => ({ ...prev, [item.id]: e.target.value }));
                              }}
                              className="w-28 rounded border border-slate-300 px-2 py-1 text-sm"
                            />
                          ) : (
                            <div className="space-y-1">
                              <button
                                type="button"
                                onClick={() => void toggleItemIncluded(item, true)}
                                className="text-xs text-indigo-600 hover:text-indigo-700 cursor-pointer"
                              >
                                {selectedAssetIds.length} unit(s) selected
                              </button>
                              {checked && (
                                <div className="flex flex-wrap gap-2 max-w-md">
                                  {itemAssets.map((asset) => {
                                    const assetChecked = selectedAssetIds.includes(asset.id);
                                    return (
                                      <label key={asset.id} className="inline-flex items-center gap-1 text-xs">
                                        <input
                                          type="checkbox"
                                          checked={assetChecked}
                                          onChange={(e) => {
                                            setCountedAssets((prev) => {
                                              const cur = prev[item.id] ?? [];
                                              return {
                                                ...prev,
                                                [item.id]: e.target.checked
                                                  ? [...cur, asset.id]
                                                  : cur.filter((id) => id !== asset.id),
                                              };
                                            });
                                          }}
                                        />
                                        <span className="font-mono">{asset.assetTag}</span>
                                        <span className="text-slate-400">({asset.status})</span>
                                      </label>
                                    );
                                  })}
                                </div>
                              )}
                            </div>
                          )}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}

          <div className="flex justify-end">
            <button
              type="button"
              disabled={createMutation.isPending}
              onClick={() => createMutation.mutate()}
              className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              {createMutation.isPending ? 'Saving draft...' : 'Save Stocktake Draft'}
            </button>
          </div>
        </div>
      )}

      {/* Existing Stocktakes & Review */}
      <div className="grid grid-cols-1 lg:grid-cols-12 gap-6">
        <div className="lg:col-span-5 rounded-xl bg-white border border-slate-200 p-5 space-y-4">
          <div className="flex items-center justify-between">
            <h2 className="text-lg font-semibold text-slate-900">Stocktakes</h2>
            <select
              aria-label="Filter stocktake status"
              value={statusFilter}
              onChange={(e) => setStatusFilter(e.target.value)}
              className="rounded-lg border border-slate-300 bg-white px-2 py-1 text-xs"
            >
              <option value="">All statuses</option>
              <option value="Draft">Draft</option>
              <option value="Applied">Applied</option>
              <option value="Cancelled">Cancelled</option>
            </select>
          </div>

          {stocktakes.length === 0 ? (
            <p className="text-sm text-slate-500">No stocktakes recorded yet.</p>
          ) : (
            <ul className="space-y-2">
              {stocktakes.map((st) => (
                <li key={st.id}>
                  <button
                    type="button"
                    onClick={() => {
                      setApplyResult(null);
                      setSelectedStocktakeId(st.id);
                    }}
                    className={`w-full text-left rounded-lg border p-3 transition-colors cursor-pointer ${
                      selectedStocktakeId === st.id
                        ? 'border-indigo-500 bg-indigo-50/50'
                        : 'border-slate-200 hover:bg-slate-50'
                    }`}
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-sm font-semibold text-slate-900">
                        {formatIstDateTime(st.countedAt)}
                      </span>
                      <span className="rounded-full bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-700">
                        {st.status}
                      </span>
                    </div>
                    {st.notes && <p className="text-xs text-slate-600 mt-1">{st.notes}</p>}
                    {st.reason && <p className="text-xs text-emerald-700 mt-1">Reason: {st.reason}</p>}
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>

        <div className="lg:col-span-7 rounded-xl bg-white border border-slate-200 p-5 space-y-4">
          <h2 className="text-lg font-semibold text-slate-900">Stocktake Review</h2>

          {!selectedStocktakeId ? (
            <p className="text-sm text-slate-500">Select a stocktake on the left to review discrepancies.</p>
          ) : detailQuery.isLoading || !detail ? (
            <p className="text-sm text-slate-500">Loading stocktake details...</p>
          ) : (
            <div className="space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2 text-sm text-slate-600">
                <span>
                  Status: <strong className="text-slate-900">{detail.stocktake.status}</strong> · Counted{' '}
                  {formatIstDateTime(detail.stocktake.countedAt)}
                </span>
                {detail.stocktake.status === 'Draft' && (
                  <button
                    type="button"
                    disabled={cancelMutation.isPending}
                    onClick={() => cancelMutation.mutate(detail.stocktake.id)}
                    className="rounded-lg border border-slate-300 px-3 py-1 text-xs font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
                  >
                    Cancel draft
                  </button>
                )}
              </div>

              <div className="overflow-x-auto border border-slate-200 rounded-lg">
                <table className="w-full text-sm text-left">
                  <thead className="bg-slate-50 text-xs uppercase text-slate-500">
                    <tr>
                      <th className="py-2 px-3">Item</th>
                      <th className="py-2 px-3">Expected</th>
                      <th className="py-2 px-3">Counted</th>
                      <th className="py-2 px-3">Delta</th>
                      <th className="py-2 px-3">Current Avail</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {detail.lines.map((line) => (
                      <tr key={line.itemId}>
                        <td className="py-2 px-3">
                          <div className="font-medium text-slate-900">{line.name}</div>
                          <div className="font-mono text-xs text-slate-500">{line.sku}</div>
                          {line.movedSinceCount && (
                            <span className="inline-block mt-1 rounded bg-amber-100 px-2 py-0.5 text-xs text-amber-800">
                              Moved since count
                            </span>
                          )}
                        </td>
                        <td className="py-2 px-3">{formatApiQuantity(line.expectedAvailable)}</td>
                        <td className="py-2 px-3">{formatApiQuantity(line.countedQty)}</td>
                        <td className="py-2 px-3 font-medium">
                          {Number(line.delta) > 0 ? `+${formatApiQuantity(line.delta)}` : formatApiQuantity(line.delta)}
                        </td>
                        <td className="py-2 px-3">{formatApiQuantity(line.currentAvailable)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              {detail.stocktake.status === 'Draft' && canApply && (
                <form
                  onSubmit={(e) => {
                    e.preventDefault();
                    applyMutation.mutate();
                  }}
                  className="rounded-lg bg-slate-50 border border-slate-200 p-4 space-y-3"
                >
                  <label className="block text-sm">
                    <span className="text-xs font-medium text-slate-700">
                      Apply reason (mandatory)
                    </span>
                    <input
                      type="text"
                      required
                      aria-label="Apply stocktake reason"
                      placeholder="e.g. Monthly shelf audit reconciliation"
                      value={applyReason}
                      onChange={(e) => setApplyReason(e.target.value)}
                      className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm"
                    />
                  </label>
                  <button
                    type="submit"
                    disabled={applyMutation.isPending || !applyReason.trim()}
                    className="rounded-lg bg-emerald-600 px-4 py-2 text-sm font-medium text-white hover:bg-emerald-700 disabled:opacity-50 cursor-pointer"
                  >
                    {applyMutation.isPending ? 'Applying...' : 'Apply Adjustments'}
                  </button>
                </form>
              )}

              {applyResult && (
                <div className="rounded-lg border border-emerald-200 bg-emerald-50 p-4 text-sm space-y-2">
                  <div className="font-semibold text-emerald-900">
                    Applied {applyResult.adjustments.length} item adjustment(s)
                  </div>
                  {applyResult.warnings.length > 0 && (
                    <ul className="text-xs text-amber-800 list-disc pl-5">
                      {applyResult.warnings.map((w) => (
                        <li key={w.assetUnitId}>
                          {w.sku} asset {w.assetTag} skipped ({w.status})
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              )}
            </div>
          )}
        </div>
      </div>
    </section>
  );
}

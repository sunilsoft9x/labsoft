import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { getItemAssets, getItemLedger } from '../../api/inventory';
import { Item } from '../../api/types';
import { formatApiQuantity, formatSignedApiQuantity } from '../../lib/decimal';
import { formatIstDateTime } from '../../lib/time';

interface ItemLedgerDrawerProps {
  labId: string;
  item: Item;
  canViewCost: boolean;
  onClose: () => void;
}

export function ItemLedgerDrawer({
  labId,
  item,
  canViewCost,
  onClose,
}: ItemLedgerDrawerProps) {
  const [tab, setTab] = useState<'ledger' | 'assets'>('ledger');

  const ledgerQuery = useQuery({
    queryKey: ['item-ledger', labId, item.id],
    queryFn: () => getItemLedger(labId, item.id),
  });

  const assetsQuery = useQuery({
    queryKey: ['item-assets', labId, item.id],
    queryFn: () => getItemAssets(labId, item.id),
    enabled: item.tracking === 'Serialised',
  });

  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-label={`Item ledger for ${item.name}`}
      className="fixed inset-0 z-50 flex justify-end bg-slate-900/40"
    >
      <div className="bg-white w-full max-w-4xl h-full overflow-y-auto shadow-2xl border-l border-slate-200 p-6 flex flex-col gap-5">
        <div className="flex items-start justify-between gap-4 border-b border-slate-200 pb-4">
          <div className="space-y-1">
            <div className="text-xs font-mono text-indigo-700">LS1:I:{item.sku}</div>
            <h2 className="text-xl font-semibold text-slate-900">{item.name}</h2>
            <p className="text-sm text-slate-600">
              {item.category} · {item.kind} · {item.tracking} · Available{' '}
              <span className="font-mono font-medium text-slate-900">
                {formatApiQuantity(item.availableQty)}
              </span>{' '}
              / Total{' '}
              <span className="font-mono font-medium text-slate-900">
                {formatApiQuantity(item.totalQty)}
              </span>{' '}
              {item.unitCode}
            </p>
          </div>
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
          >
            Close
          </button>
        </div>

        {item.tracking === 'Serialised' && (
          <div className="flex gap-2 border-b border-slate-200 pb-2">
            <button
              type="button"
              onClick={() => setTab('ledger')}
              className={`rounded-lg px-3 py-1.5 text-sm font-medium cursor-pointer ${
                tab === 'ledger'
                  ? 'bg-indigo-50 text-indigo-700'
                  : 'text-slate-600 hover:bg-slate-100'
              }`}
            >
              Stock Ledger
            </button>
            <button
              type="button"
              onClick={() => setTab('assets')}
              className={`rounded-lg px-3 py-1.5 text-sm font-medium cursor-pointer ${
                tab === 'assets'
                  ? 'bg-indigo-50 text-indigo-700'
                  : 'text-slate-600 hover:bg-slate-100'
              }`}
            >
              Serialised Assets ({assetsQuery.data?.length ?? '…'})
            </button>
          </div>
        )}

        {tab === 'ledger' && (
          <div className="space-y-3">
            {ledgerQuery.isLoading && (
              <p className="text-sm text-slate-500">Loading stock ledger...</p>
            )}
            {ledgerQuery.isError && (
              <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-800">
                {(ledgerQuery.error as Error).message}
              </div>
            )}
            {ledgerQuery.data && ledgerQuery.data.length === 0 && (
              <p className="text-sm text-slate-500">
                No ledger transactions recorded yet for this item.
              </p>
            )}
            {ledgerQuery.data && ledgerQuery.data.length > 0 && (
              <div className="overflow-x-auto rounded-xl border border-slate-200">
                <table className="min-w-full divide-y divide-slate-200 text-sm">
                  <thead className="bg-slate-50 text-left text-xs font-semibold uppercase tracking-wider text-slate-500">
                    <tr>
                      <th className="px-3 py-2.5">Seq</th>
                      <th className="px-3 py-2.5">Timestamp (IST)</th>
                      <th className="px-3 py-2.5">Action</th>
                      <th className="px-3 py-2.5 text-right">Δ Total</th>
                      <th className="px-3 py-2.5 text-right">Δ Avail</th>
                      <th className="px-3 py-2.5 text-right">After (Avail/Total)</th>
                      <th className="px-3 py-2.5">Ref / Notes</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100 bg-white">
                    {ledgerQuery.data.map((entry) => (
                      <tr key={entry.sequence} className="hover:bg-slate-50">
                        <td className="px-3 py-2 font-mono text-xs text-slate-500">
                          #{entry.sequence}
                        </td>
                        <td className="px-3 py-2 text-xs text-slate-700 whitespace-nowrap">
                          {formatIstDateTime(entry.createdAt)}
                        </td>
                        <td className="px-3 py-2">
                          <span className="inline-flex rounded-full bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-800">
                            {entry.action}
                          </span>
                          {entry.assetTag && (
                            <div className="text-xs font-mono text-slate-500 mt-0.5">
                              {entry.assetTag}
                            </div>
                          )}
                        </td>
                        <td className="px-3 py-2 text-right font-mono text-xs">
                          {formatSignedApiQuantity(entry.deltaTotal)}
                        </td>
                        <td className="px-3 py-2 text-right font-mono text-xs">
                          {formatSignedApiQuantity(entry.deltaAvailable)}
                        </td>
                        <td className="px-3 py-2 text-right font-mono text-xs text-slate-800 whitespace-nowrap">
                          {formatApiQuantity(entry.availableAfter)} /{' '}
                          {formatApiQuantity(entry.totalAfter)}
                        </td>
                        <td className="px-3 py-2 text-xs text-slate-600">
                          <div className="font-medium text-slate-700">{entry.referenceType}</div>
                          {entry.actorName && <div>By: {entry.actorName}</div>}
                          {entry.notes && <div className="text-slate-500">{entry.notes}</div>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}

        {tab === 'assets' && item.tracking === 'Serialised' && (
          <div className="space-y-3">
            {assetsQuery.isLoading && (
              <p className="text-sm text-slate-500">Loading serialised asset units...</p>
            )}
            {assetsQuery.isError && (
              <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-800">
                {(assetsQuery.error as Error).message}
              </div>
            )}
            {assetsQuery.data && assetsQuery.data.length === 0 && (
              <p className="text-sm text-slate-500">No asset units registered for this item.</p>
            )}
            {assetsQuery.data && assetsQuery.data.length > 0 && (
              <div className="overflow-x-auto rounded-xl border border-slate-200">
                <table className="min-w-full divide-y divide-slate-200 text-sm">
                  <thead className="bg-slate-50 text-left text-xs font-semibold uppercase tracking-wider text-slate-500">
                    <tr>
                      <th className="px-3 py-2.5">Asset Tag</th>
                      <th className="px-3 py-2.5">Label</th>
                      <th className="px-3 py-2.5">Serial No</th>
                      <th className="px-3 py-2.5">Status</th>
                      {canViewCost && <th className="px-3 py-2.5 text-right">Cost (INR)</th>}
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100 bg-white">
                    {assetsQuery.data.map((asset) => (
                      <tr key={asset.id}>
                        <td className="px-3 py-2 font-mono text-xs font-medium text-slate-900">
                          {asset.assetTag}
                        </td>
                        <td className="px-3 py-2 font-mono text-xs text-slate-500">
                          LS1:A:{asset.assetTag}
                        </td>
                        <td className="px-3 py-2 text-xs text-slate-700">
                          {asset.serialNo ?? '—'}
                        </td>
                        <td className="px-3 py-2">
                          <span className="inline-flex rounded-full bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-800">
                            {asset.status}
                          </span>
                        </td>
                        {canViewCost && (
                          <td className="px-3 py-2 text-right font-mono text-xs text-slate-700">
                            {asset.acquisitionCost !== null && asset.acquisitionCost !== undefined
                              ? String(asset.acquisitionCost)
                              : '—'}
                          </td>
                        )}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}
      </div>
    </div>
  );
}

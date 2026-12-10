import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createItem, listItems, listLocations, listUnits, updateItem } from '../../api/inventory';
import { Item, ItemKind, ItemRequest } from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { hasLabPermission } from '../../auth/permissions';
import { formatApiQuantity, parseQuantityThousandths } from '../../lib/decimal';
import { flattenLocations } from '../storage/locationTree';
import { ItemFormModal } from './ItemFormModal';
import { ItemLedgerDrawer } from './ItemLedgerDrawer';

function isLowStock(item: Item): boolean {
  const minT = parseQuantityThousandths(String(item.minThreshold));
  const availT = parseQuantityThousandths(String(item.availableQty));
  return minT !== null && availT !== null && minT > 0 && availT <= minT;
}

export function ItemsPage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();

  const [search, setSearch] = useState('');
  const [locationFilter, setLocationFilter] = useState('');
  const [kindFilter, setKindFilter] = useState<'all' | ItemKind>('all');
  const [modalItem, setModalItem] = useState<Item | null | undefined>(undefined);
  const [ledgerItem, setLedgerItem] = useState<Item | null>(null);

  const labId = activeLab?.id ?? '';
  const canEditItems = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'items.edit', ['full']),
  );
  const canViewCost = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'cost.view', ['full']),
  );

  const itemsQuery = useQuery({
    queryKey: ['lab-items', labId, search, locationFilter],
    queryFn: () =>
      listItems(labId, {
        search: search.trim() || undefined,
        locationId: locationFilter || undefined,
      }),
    enabled: Boolean(labId),
  });

  const locationsQuery = useQuery({
    queryKey: ['lab-locations', labId],
    queryFn: () => listLocations(labId),
    enabled: Boolean(labId),
  });

  const unitsQuery = useQuery({
    queryKey: ['units'],
    queryFn: listUnits,
    enabled: Boolean(labId),
  });

  const flatLocations = useMemo(
    () => flattenLocations(locationsQuery.data ?? []),
    [locationsQuery.data],
  );
  const locationById = useMemo(
    () => new Map(flatLocations.map((loc) => [loc.id, loc])),
    [flatLocations],
  );

  const filteredItems = useMemo(() => {
    const items = itemsQuery.data ?? [];
    if (kindFilter === 'all') {
      return items;
    }
    return items.filter((item) => item.kind === kindFilter);
  }, [itemsQuery.data, kindFilter]);

  const saveMutation = useMutation({
    mutationFn: (args: { itemId: string | null; payload: ItemRequest }) =>
      args.itemId ? updateItem(labId, args.itemId, args.payload) : createItem(labId, args.payload),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['lab-items', labId] });
      setModalItem(undefined);
    },
  });

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Items</h1>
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
          <h1 className="text-2xl font-semibold text-slate-900">Items Catalogue</h1>
          <p className="text-sm text-slate-600">
            Inventory catalogue, stock levels, thresholds, and ledger history for {activeLab.name}.
          </p>
        </div>

        {canEditItems && (
          <button
            type="button"
            onClick={() => setModalItem(null)}
            className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 cursor-pointer"
          >
            Add item
          </button>
        )}
      </div>

      <div className="rounded-xl bg-white border border-slate-200 p-4 grid grid-cols-1 sm:grid-cols-3 gap-3">
        <label className="block text-sm">
          <span className="text-xs font-medium text-slate-500">Search SKU or Name</span>
          <input
            type="search"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Search by SKU or name..."
            className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
          />
        </label>

        <label className="block text-sm">
          <span className="text-xs font-medium text-slate-500">Storage Location</span>
          <select
            value={locationFilter}
            onChange={(e) => setLocationFilter(e.target.value)}
            className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
          >
            <option value="">All locations</option>
            {flatLocations.map((loc) => (
              <option key={loc.id} value={loc.id}>
                {loc.path}
              </option>
            ))}
          </select>
        </label>

        <label className="block text-sm">
          <span className="text-xs font-medium text-slate-500">Kind</span>
          <select
            value={kindFilter}
            onChange={(e) => setKindFilter(e.target.value as 'all' | ItemKind)}
            className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
          >
            <option value="all">All kinds</option>
            <option value="Returnable">Returnable</option>
            <option value="Consumable">Consumable</option>
          </select>
        </label>
      </div>

      {itemsQuery.isLoading && (
        <div className="rounded-xl bg-white border border-slate-200 p-6 text-sm text-slate-500">
          Loading items...
        </div>
      )}

      {itemsQuery.isError && (
        <div
          role="alert"
          className="rounded-xl border border-red-200 bg-red-50 p-4 text-sm text-red-800"
        >
          {(itemsQuery.error as Error).message}
        </div>
      )}

      {itemsQuery.data && (
        <div className="rounded-xl bg-white border border-slate-200 overflow-hidden">
          {filteredItems.length === 0 ? (
            <div className="p-6 text-sm text-slate-500">
              No items match the selected filters.
            </div>
          ) : (
            <div className="overflow-x-auto">
              <table className="min-w-full divide-y divide-slate-200 text-sm">
                <thead className="bg-slate-50 text-left text-xs font-semibold uppercase tracking-wider text-slate-500">
                  <tr>
                    <th className="px-4 py-3">SKU</th>
                    <th className="px-4 py-3">Item</th>
                    <th className="px-4 py-3">Type</th>
                    <th className="px-4 py-3">Location</th>
                    <th className="px-4 py-3 text-right">Available / Total</th>
                    <th className="px-4 py-3 text-right">Min</th>
                    {canViewCost && <th className="px-4 py-3 text-right">Avg Cost (INR)</th>}
                    <th className="px-4 py-3 text-right">Actions</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100 bg-white">
                  {filteredItems.map((item) => {
                    const loc = item.locationId ? locationById.get(item.locationId) : undefined;
                    const lowStock = isLowStock(item);
                    return (
                      <tr key={item.id} className="hover:bg-slate-50">
                        <td className="px-4 py-3 font-mono text-xs font-medium text-slate-900 whitespace-nowrap">
                          {item.sku}
                          <div className="text-[11px] font-normal text-slate-400">
                            LS1:I:{item.sku}
                          </div>
                        </td>
                        <td className="px-4 py-3">
                          <div className="font-medium text-slate-900 flex items-center gap-2">
                            <span>{item.name}</span>
                            {lowStock && (
                              <span className="inline-flex rounded-full bg-amber-100 px-2 py-0.5 text-xs font-medium text-amber-800">
                                Low stock
                              </span>
                            )}
                          </div>
                          <div className="text-xs text-slate-500">{item.category}</div>
                        </td>
                        <td className="px-4 py-3 text-xs text-slate-700 whitespace-nowrap">
                          <div>{item.kind}</div>
                          <div className="text-slate-500">{item.tracking}</div>
                        </td>
                        <td className="px-4 py-3 text-xs text-slate-700">
                          {loc ? loc.path : <span className="text-slate-400">Unassigned</span>}
                        </td>
                        <td className="px-4 py-3 text-right font-mono text-xs whitespace-nowrap">
                          <span className="font-semibold text-slate-900">
                            {formatApiQuantity(item.availableQty)}
                          </span>{' '}
                          / {formatApiQuantity(item.totalQty)} {item.unitCode}
                        </td>
                        <td className="px-4 py-3 text-right font-mono text-xs text-slate-600 whitespace-nowrap">
                          {formatApiQuantity(item.minThreshold)}
                        </td>
                        {canViewCost && (
                          <td className="px-4 py-3 text-right font-mono text-xs text-slate-700 whitespace-nowrap">
                            {item.averageUnitCost !== null && item.averageUnitCost !== undefined
                              ? String(item.averageUnitCost)
                              : '—'}
                          </td>
                        )}
                        <td className="px-4 py-3 text-right whitespace-nowrap space-x-2">
                          <button
                            type="button"
                            onClick={() => setLedgerItem(item)}
                            className="rounded-lg border border-slate-300 bg-white px-2.5 py-1 text-xs font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
                          >
                            View ledger
                          </button>
                          {canEditItems && (
                            <button
                              type="button"
                              onClick={() => setModalItem(item)}
                              className="rounded-lg border border-indigo-200 bg-indigo-50 px-2.5 py-1 text-xs font-medium text-indigo-700 hover:bg-indigo-100 cursor-pointer"
                            >
                              Edit
                            </button>
                          )}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {modalItem !== undefined && (
        <ItemFormModal
          initialItem={modalItem}
          locations={flatLocations}
          units={unitsQuery.data ?? []}
          isSubmitting={saveMutation.isPending}
          onClose={() => setModalItem(undefined)}
          onSubmit={async (payload) => {
            await saveMutation.mutateAsync({
              itemId: modalItem ? modalItem.id : null,
              payload,
            });
          }}
        />
      )}

      {ledgerItem && (
        <ItemLedgerDrawer
          labId={labId}
          item={ledgerItem}
          canViewCost={canViewCost}
          onClose={() => setLedgerItem(null)}
        />
      )}
    </section>
  );
}

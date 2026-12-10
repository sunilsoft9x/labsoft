import { FormEvent, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createLocation, listItems, listLocations } from '../../api/inventory';
import { ApiError, Item, StorageLocation, StorageLocationLevel } from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { hasLabPermission } from '../../auth/permissions';
import { formatApiQuantity } from '../../lib/decimal';
import { ItemLedgerDrawer } from '../items/ItemLedgerDrawer';
import { findLocationNode } from './locationTree';

const CHILD_LEVEL: Record<StorageLocationLevel, StorageLocationLevel | null> = {
  Almirah: 'Shelf',
  Shelf: 'Box',
  Box: null,
};

function TreeNode({
  node,
  depth,
  selectedId,
  onSelect,
}: {
  node: StorageLocation;
  depth: number;
  selectedId: string | null;
  onSelect: (id: string) => void;
}) {
  const [expanded, setExpanded] = useState(true);
  const isSelected = node.id === selectedId;
  const hasChildren = node.children.length > 0;

  return (
    <li className="space-y-1">
      <div
        className={`flex items-center gap-1.5 rounded-lg px-2 py-1.5 text-sm transition-colors ${
          isSelected
            ? 'bg-indigo-50 text-indigo-800 font-medium'
            : 'text-slate-700 hover:bg-slate-100'
        }`}
        style={{ paddingLeft: `${depth * 16 + 8}px` }}
      >
        {hasChildren ? (
          <button
            type="button"
            aria-label={expanded ? `Collapse ${node.code}` : `Expand ${node.code}`}
            onClick={() => setExpanded((prev) => !prev)}
            className="w-5 h-5 flex items-center justify-center rounded text-xs text-slate-500 hover:bg-slate-200 cursor-pointer"
          >
            {expanded ? '▾' : '▸'}
          </button>
        ) : (
          <span className="w-5 h-5 inline-block" />
        )}

        <button
          type="button"
          onClick={() => onSelect(node.id)}
          className="flex-1 text-left flex items-center justify-between gap-2 cursor-pointer"
        >
          <span>
            <span className="font-mono text-xs">{node.code}</span>
            {node.description && (
              <span className="ml-2 text-xs text-slate-500">{node.description}</span>
            )}
          </span>
          <span className="rounded bg-slate-100 px-1.5 py-0.5 text-[11px] font-medium text-slate-600">
            {node.level}
          </span>
        </button>
      </div>

      {hasChildren && expanded && (
        <ul className="space-y-1">
          {node.children.map((child) => (
            <TreeNode
              key={child.id}
              node={child}
              depth={depth + 1}
              selectedId={selectedId}
              onSelect={onSelect}
            />
          ))}
        </ul>
      )}
    </li>
  );
}

export function StoragePage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();

  const labId = activeLab?.id ?? '';
  const canEditItems = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'items.edit', ['full']),
  );
  const canViewCost = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'cost.view', ['full']),
  );

  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [newAlmirahCode, setNewAlmirahCode] = useState('');
  const [newAlmirahDesc, setNewAlmirahDesc] = useState('');
  const [newChildCode, setNewChildCode] = useState('');
  const [newChildDesc, setNewChildDesc] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [ledgerItem, setLedgerItem] = useState<Item | null>(null);

  const locationsQuery = useQuery({
    queryKey: ['lab-locations', labId],
    queryFn: () => listLocations(labId),
    enabled: Boolean(labId),
  });

  const tree = locationsQuery.data ?? [];
  const selectedNode = useMemo(
    () => findLocationNode(tree, selectedId) ?? tree[0] ?? null,
    [tree, selectedId],
  );
  const effectiveSelectedId = selectedNode?.id ?? null;

  const locationItemsQuery = useQuery({
    queryKey: ['lab-items-by-location', labId, effectiveSelectedId],
    queryFn: () => listItems(labId, { locationId: effectiveSelectedId! }),
    enabled: Boolean(labId && effectiveSelectedId),
  });

  const createLocationMutation = useMutation({
    mutationFn: (payload: {
      level: StorageLocationLevel;
      parentId: string | null;
      code: string;
      description: string | null;
    }) => createLocation(labId, payload),
    onSuccess: async (created) => {
      setFormError(null);
      await queryClient.invalidateQueries({ queryKey: ['lab-locations', labId] });
      setSelectedId(created.id);
    },
    onError: (error) => {
      setFormError(
        error instanceof ApiError
          ? error.message
          : error instanceof Error
            ? error.message
            : 'Failed to create storage location.',
      );
    },
  });

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Storage</h1>
        <p className="mt-2 text-sm text-slate-600">
          No active laboratory is assigned to your account.
        </p>
      </section>
    );
  }

  const childLevel = selectedNode ? CHILD_LEVEL[selectedNode.level] : null;

  const handleCreateAlmirah = async (event: FormEvent) => {
    event.preventDefault();
    setFormError(null);
    if (!newAlmirahCode.trim()) {
      setFormError('Almirah code is required.');
      return;
    }
    await createLocationMutation.mutateAsync({
      level: 'Almirah',
      parentId: null,
      code: newAlmirahCode.trim(),
      description: newAlmirahDesc.trim() || null,
    });
    setNewAlmirahCode('');
    setNewAlmirahDesc('');
  };

  const handleCreateChild = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedNode || !childLevel) {
      return;
    }
    setFormError(null);
    if (!newChildCode.trim()) {
      setFormError(`${childLevel} code is required.`);
      return;
    }
    await createLocationMutation.mutateAsync({
      level: childLevel,
      parentId: selectedNode.id,
      code: newChildCode.trim(),
      description: newChildDesc.trim() || null,
    });
    setNewChildCode('');
    setNewChildDesc('');
  };

  return (
    <section className="space-y-5">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Storage Hierarchy</h1>
        <p className="text-sm text-slate-600">
          Browse and manage Almirah, Shelf, and Box locations in {activeLab.name}.
        </p>
      </div>

      {formError && (
        <div
          role="alert"
          className="rounded-xl border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800"
        >
          {formError}
        </div>
      )}

      <div className="grid grid-cols-1 lg:grid-cols-12 gap-5 items-start">
        <div className="lg:col-span-5 rounded-xl bg-white border border-slate-200 p-4 space-y-4">
          <div className="flex items-center justify-between">
            <h2 className="text-sm font-semibold uppercase tracking-wider text-slate-500">
              Location Tree
            </h2>
            <span className="text-xs text-slate-400">{tree.length} almirahs</span>
          </div>

          {locationsQuery.isLoading && (
            <p className="text-sm text-slate-500">Loading storage locations...</p>
          )}
          {locationsQuery.isError && (
            <div role="alert" className="text-sm text-red-700">
              {(locationsQuery.error as Error).message}
            </div>
          )}

          {locationsQuery.data && tree.length === 0 && (
            <p className="text-sm text-slate-500">No storage locations configured yet.</p>
          )}

          {tree.length > 0 && (
            <ul aria-label="Storage location tree" className="space-y-1">
              {tree.map((node) => (
                <TreeNode
                  key={node.id}
                  node={node}
                  depth={0}
                  selectedId={effectiveSelectedId}
                  onSelect={setSelectedId}
                />
              ))}
            </ul>
          )}

          {canEditItems && (
            <form
              onSubmit={handleCreateAlmirah}
              className="border-t border-slate-200 pt-4 space-y-2.5"
            >
              <div className="text-xs font-semibold uppercase tracking-wider text-slate-500">
                Add Almirah
              </div>
              <input
                type="text"
                value={newAlmirahCode}
                onChange={(e) => setNewAlmirahCode(e.target.value)}
                placeholder="Almirah code (e.g. ALM02)"
                aria-label="New almirah code"
                className="block w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
              <input
                type="text"
                value={newAlmirahDesc}
                onChange={(e) => setNewAlmirahDesc(e.target.value)}
                placeholder="Description (optional)"
                aria-label="New almirah description"
                className="block w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
              <button
                type="submit"
                disabled={createLocationMutation.isPending}
                className="w-full rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
              >
                Create Almirah
              </button>
            </form>
          )}
        </div>

        <div className="lg:col-span-7 space-y-4">
          {!selectedNode ? (
            <div className="rounded-xl bg-white border border-slate-200 p-6 text-sm text-slate-500">
              Select a storage location from the tree to inspect its items or add nested shelves and boxes.
            </div>
          ) : (
            <>
              <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <div className="text-xs font-mono text-indigo-700">
                      LS1:L:{selectedNode.code}
                    </div>
                    <h2 className="text-lg font-semibold text-slate-900">
                      {selectedNode.code}{' '}
                      <span className="text-sm font-normal text-slate-500">
                        ({selectedNode.level})
                      </span>
                    </h2>
                    {selectedNode.description && (
                      <p className="text-sm text-slate-600">{selectedNode.description}</p>
                    )}
                  </div>
                  <div className="text-xs text-slate-500">
                    {selectedNode.children.length} direct child location(s)
                  </div>
                </div>

                {canEditItems && childLevel && (
                  <form
                    onSubmit={handleCreateChild}
                    className="border-t border-slate-100 pt-3 flex flex-col sm:flex-row gap-2"
                  >
                    <input
                      type="text"
                      value={newChildCode}
                      onChange={(e) => setNewChildCode(e.target.value)}
                      placeholder={`New ${childLevel} code`}
                      aria-label={`New ${childLevel} code`}
                      className="flex-1 rounded-lg border border-slate-300 px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
                    />
                    <input
                      type="text"
                      value={newChildDesc}
                      onChange={(e) => setNewChildDesc(e.target.value)}
                      placeholder="Description (optional)"
                      aria-label={`New ${childLevel} description`}
                      className="flex-1 rounded-lg border border-slate-300 px-3 py-1.5 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
                    />
                    <button
                      type="submit"
                      disabled={createLocationMutation.isPending}
                      className="rounded-lg bg-indigo-600 px-3.5 py-1.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer whitespace-nowrap"
                    >
                      Add {childLevel}
                    </button>
                  </form>
                )}
              </div>

              <div className="rounded-xl bg-white border border-slate-200 overflow-hidden">
                <div className="px-4 py-3 border-b border-slate-200 flex items-center justify-between">
                  <h3 className="text-sm font-semibold text-slate-900">
                    Items in {selectedNode.code}
                  </h3>
                  <span className="text-xs text-slate-500">
                    {locationItemsQuery.data?.length ?? 0} item(s)
                  </span>
                </div>

                {locationItemsQuery.isLoading && (
                  <p className="p-4 text-sm text-slate-500">Loading items...</p>
                )}
                {locationItemsQuery.data && locationItemsQuery.data.length === 0 && (
                  <p className="p-4 text-sm text-slate-500">
                    No items are assigned directly to this location.
                  </p>
                )}
                {locationItemsQuery.data && locationItemsQuery.data.length > 0 && (
                  <div className="overflow-x-auto">
                    <table className="min-w-full divide-y divide-slate-200 text-sm">
                      <thead className="bg-slate-50 text-left text-xs font-semibold uppercase tracking-wider text-slate-500">
                        <tr>
                          <th className="px-4 py-2.5">SKU</th>
                          <th className="px-4 py-2.5">Name</th>
                          <th className="px-4 py-2.5 text-right">Available / Total</th>
                          <th className="px-4 py-2.5 text-right">Ledger</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-slate-100 bg-white">
                        {locationItemsQuery.data.map((item) => (
                          <tr key={item.id}>
                            <td className="px-4 py-2.5 font-mono text-xs font-medium text-slate-900">
                              {item.sku}
                            </td>
                            <td className="px-4 py-2.5 text-slate-800">{item.name}</td>
                            <td className="px-4 py-2.5 text-right font-mono text-xs text-slate-700">
                              {formatApiQuantity(item.availableQty)} /{' '}
                              {formatApiQuantity(item.totalQty)} {item.unitCode}
                            </td>
                            <td className="px-4 py-2.5 text-right">
                              <button
                                type="button"
                                onClick={() => setLedgerItem(item)}
                                className="rounded-lg border border-slate-300 bg-white px-2.5 py-1 text-xs font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
                              >
                                View ledger
                              </button>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            </>
          )}
        </div>
      </div>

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

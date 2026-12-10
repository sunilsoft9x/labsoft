import { FormEvent, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  approvePurchaseOrder,
  createPurchaseOrder,
  listPurchaseOrders,
  receivePurchaseOrder,
  submitPurchaseOrder,
  updatePurchaseOrderDraft,
} from '../../api/governance';
import { listItems } from '../../api/inventory';
import {
  ApiError,
  GoodsReceiptLineInput,
  Item,
  PurchaseOrder,
  PurchaseOrderLineInput,
} from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { getApprovalCapability, hasLabPermission } from '../../auth/permissions';
import { formatApiQuantity, subtractQuantities } from '../../lib/decimal';
import { formatIstDateTime } from '../../lib/time';

interface DraftLineState {
  itemId: string;
  quantityOrdered: string;
  unitCost: string;
}

interface ReceiptLineState {
  lineId: string;
  itemName: string;
  itemSku: string;
  tracking: string;
  unitCode: string;
  remaining: string;
  quantityReceived: string;
  unitCost: string;
  assetTagsText: string;
}

function getErr(err: unknown, fallback: string): string {
  if (err instanceof ApiError) return err.message;
  if (err instanceof Error) return err.message;
  return fallback;
}

export function PurchaseOrdersPage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();
  const labId = activeLab?.id ?? '';

  const [statusFilter, setStatusFilter] = useState('all');
  const [banner, setBanner] = useState<{ kind: 'success' | 'error'; message: string } | null>(null);

  // Create / Edit Draft modal state
  const [draftModalOpen, setDraftModalOpen] = useState(false);
  const [editingPo, setEditingPo] = useState<PurchaseOrder | null>(null);
  const [poNumber, setPoNumber] = useState('');
  const [vendorName, setVendorName] = useState('');
  const [poNotes, setPoNotes] = useState('');
  const [draftLines, setDraftLines] = useState<DraftLineState[]>([]);

  // Goods receipt modal state
  const [receiptPo, setReceiptPo] = useState<PurchaseOrder | null>(null);
  const [receiptLines, setReceiptLines] = useState<ReceiptLineState[]>([]);

  const canRequest = Boolean(me?.isSuperAdmin || hasLabPermission(activeLab, 'po.request', ['full']));
  const canReceive = Boolean(me?.isSuperAdmin || hasLabPermission(activeLab, 'po.receive', ['full']));
  const approveCap = getApprovalCapability(me, activeLab, 'po.approve');

  const ordersQuery = useQuery({
    queryKey: ['lab-purchase-orders', labId, statusFilter],
    queryFn: () => listPurchaseOrders(labId, statusFilter),
    enabled: Boolean(labId),
  });

  const itemsQuery = useQuery({
    queryKey: ['lab-items', labId, 'all'],
    queryFn: () => listItems(labId),
    enabled: Boolean(labId),
  });

  const invalidate = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['lab-purchase-orders', labId] }),
      queryClient.invalidateQueries({ queryKey: ['lab-items', labId] }),
    ]);
  };

  const saveDraftMutation = useMutation({
    mutationFn: async () => {
      const parsedLines: PurchaseOrderLineInput[] = draftLines.map((line) => ({
        itemId: line.itemId,
        quantityOrdered: Number(line.quantityOrdered),
        unitCost: Number(line.unitCost),
      }));
      if (editingPo) {
        await updatePurchaseOrderDraft(editingPo.id, {
          vendorName: vendorName.trim(),
          notes: poNotes.trim() || null,
          lines: parsedLines,
        });
        return { action: 'updated' as const };
      }
      await createPurchaseOrder(labId, {
        poNumber: poNumber.trim(),
        vendorName: vendorName.trim(),
        notes: poNotes.trim() || null,
        lines: parsedLines,
      });
      return { action: 'created' as const };
    },
    onSuccess: async (res) => {
      setDraftModalOpen(false);
      setEditingPo(null);
      setBanner({
        kind: 'success',
        message: res.action === 'created' ? 'Draft purchase order created.' : 'Draft purchase order updated.',
      });
      await invalidate();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to save purchase order.') }),
  });

  const submitMutation = useMutation({
    mutationFn: (poId: string) => submitPurchaseOrder(poId),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Purchase order submitted for approval.' });
      await invalidate();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to submit PO.') }),
  });

  const approveMutation = useMutation({
    mutationFn: (poId: string) => approvePurchaseOrder(poId),
    onSuccess: async () => {
      setBanner({ kind: 'success', message: 'Purchase order approved.' });
      await invalidate();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to approve PO.') }),
  });

  const receiveMutation = useMutation({
    mutationFn: async () => {
      if (!receiptPo) throw new Error('No PO selected.');
      const payloadLines: GoodsReceiptLineInput[] = receiptLines
        .filter((line) => line.quantityReceived.trim() !== '' && Number(line.quantityReceived) > 0)
        .map((line) => ({
          lineId: line.lineId,
          quantityReceived: Number(line.quantityReceived),
          unitCost: Number(line.unitCost),
          assetTags:
            line.tracking === 'Serialised'
              ? line.assetTagsText
                  .split(/[\n,]/)
                  .map((t) => t.trim())
                  .filter(Boolean)
              : undefined,
        }));
      return receivePurchaseOrder(receiptPo.id, { lines: payloadLines });
    },
    onSuccess: async (res) => {
      setReceiptPo(null);
      setBanner({ kind: 'success', message: `Goods receipt recorded (${res.status}).` });
      await invalidate();
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Goods receipt failed.') }),
  });

  if (!activeLab) {
    return (
      <section className="rounded-xl bg-white border border-slate-200 p-6">
        <h1 className="text-xl font-semibold text-slate-900">Purchase Orders</h1>
        <p className="mt-2 text-sm text-slate-600">Select an active laboratory to manage purchase orders.</p>
      </section>
    );
  }

  const items: Item[] = itemsQuery.data ?? [];
  const orders: PurchaseOrder[] = ordersQuery.data ?? [];

  const openCreateModal = () => {
    setEditingPo(null);
    setPoNumber(`PO-${new Date().getFullYear()}-${String(Date.now()).slice(-4)}`);
    setVendorName('');
    setPoNotes('');
    setDraftLines(items[0] ? [{ itemId: items[0].id, quantityOrdered: '1', unitCost: '100' }] : []);
    setDraftModalOpen(true);
  };

  const openEditModal = (po: PurchaseOrder) => {
    setEditingPo(po);
    setPoNumber(po.poNumber);
    setVendorName(po.vendorName);
    setPoNotes(po.notes ?? '');
    setDraftLines(
      po.lines.map((l) => ({
        itemId: l.itemId,
        quantityOrdered: String(l.quantityOrdered),
        unitCost: String(l.unitCost ?? 0),
      })),
    );
    setDraftModalOpen(true);
  };

  const openReceiptModal = (po: PurchaseOrder) => {
    setReceiptPo(po);
    setReceiptLines(
      po.lines
        .filter((l) => Number(subtractQuantities(String(l.quantityOrdered), String(l.quantityReceived)) ?? '0') > 0)
        .map((l) => {
          const remaining = subtractQuantities(String(l.quantityOrdered), String(l.quantityReceived)) ?? '0';
          return {
            lineId: l.id,
            itemName: l.itemName,
            itemSku: l.itemSku,
            tracking: l.tracking,
            unitCode: l.unitCode,
            remaining,
            quantityReceived: remaining,
            unitCost: String(l.unitCost ?? 0),
            assetTagsText: '',
          };
        }),
    );
  };

  const handleSaveDraftSubmit = (e: FormEvent) => {
    e.preventDefault();
    saveDraftMutation.mutate();
  };

  const handleReceiveSubmit = (e: FormEvent) => {
    e.preventDefault();
    receiveMutation.mutate();
  };

  return (
    <section className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold text-slate-900">Purchase Orders</h1>
          <p className="text-sm text-slate-600">
            Create purchase requests, track approvals, and record goods receipts for {activeLab.name}.
          </p>
        </div>

        <div className="flex items-center gap-3">
          <label className="text-sm flex items-center gap-2">
            <span className="text-slate-500">Status:</span>
            <select
              aria-label="Filter PO status"
              value={statusFilter}
              onChange={(e) => setStatusFilter(e.target.value)}
              className="rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
            >
              <option value="all">All</option>
              <option value="Draft">Draft</option>
              <option value="Requested">Requested</option>
              <option value="Approved">Approved</option>
              <option value="PartiallyReceived">PartiallyReceived</option>
              <option value="Received">Received</option>
            </select>
          </label>

          {canRequest && (
            <button
              type="button"
              onClick={openCreateModal}
              disabled={items.length === 0}
              className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              New Purchase Order
            </button>
          )}
        </div>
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

      {orders.length === 0 ? (
        <div className="rounded-xl bg-white border border-slate-200 p-6 text-sm text-slate-500">
          No purchase orders match the selected filter.
        </div>
      ) : (
        <div className="space-y-4">
          {orders.map((po) => {
            const isSelf = po.requestedBy === me?.id;
            return (
              <article
                key={po.id}
                data-testid={`po-card-${po.poNumber}`}
                className="rounded-xl bg-white border border-slate-200 p-5 space-y-3"
              >
                <div className="flex flex-wrap items-start justify-between gap-3">
                  <div>
                    <div className="flex items-center gap-2">
                      <h2 className="text-lg font-semibold text-slate-900">{po.poNumber}</h2>
                      <span className="rounded-full bg-slate-100 px-2.5 py-0.5 text-xs font-medium text-slate-700">
                        {po.status}
                      </span>
                    </div>
                    <p className="text-sm text-slate-600 mt-0.5">
                      Vendor: <span className="font-medium text-slate-800">{po.vendorName}</span> · Requested by{' '}
                      {po.requestedByName ?? 'Staff'} on {formatIstDateTime(po.createdAt)}
                      {po.approvedAt ? ` · Approved ${formatIstDateTime(po.approvedAt)}` : ''}
                    </p>
                    {po.notes && <p className="text-xs text-slate-500 mt-1">{po.notes}</p>}
                  </div>

                  <div className="flex flex-wrap items-center gap-2">
                    {po.status === 'Draft' && canRequest && (
                      <>
                        <button
                          type="button"
                          onClick={() => openEditModal(po)}
                          className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
                        >
                          Edit draft
                        </button>
                        <button
                          type="button"
                          disabled={submitMutation.isPending}
                          onClick={() => submitMutation.mutate(po.id)}
                          className="rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
                        >
                          Submit for approval
                        </button>
                      </>
                    )}

                    {po.status === 'Requested' && approveCap.allowed && (
                      <button
                        type="button"
                        disabled={isSelf || approveMutation.isPending}
                        onClick={() => approveMutation.mutate(po.id)}
                        title={isSelf ? 'Requester cannot approve their own PO' : undefined}
                        className="rounded-lg bg-emerald-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-emerald-700 disabled:opacity-50 cursor-pointer"
                      >
                        {approveCap.isFallback ? 'Approve (Fallback)' : 'Approve'}
                      </button>
                    )}

                    {(po.status === 'Approved' || po.status === 'PartiallyReceived') && canReceive && (
                      <button
                        type="button"
                        onClick={() => openReceiptModal(po)}
                        className="rounded-lg bg-indigo-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-indigo-700 cursor-pointer"
                      >
                        Receive goods
                      </button>
                    )}
                  </div>
                </div>

                <div className="overflow-x-auto">
                  <table className="w-full text-sm text-left border-t border-slate-100">
                    <thead className="text-xs text-slate-500 uppercase bg-slate-50">
                      <tr>
                        <th className="py-2 px-3">Item</th>
                        <th className="py-2 px-3">Ordered</th>
                        <th className="py-2 px-3">Received</th>
                        <th className="py-2 px-3">Ordered Unit Cost</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-slate-100">
                      {po.lines.map((line) => (
                        <tr key={line.id}>
                          <td className="py-2 px-3">
                            <span className="font-mono text-xs text-slate-500 mr-2">{line.itemSku}</span>
                            {line.itemName}
                          </td>
                          <td className="py-2 px-3">
                            {formatApiQuantity(line.quantityOrdered)} {line.unitCode}
                          </td>
                          <td className="py-2 px-3">
                            {formatApiQuantity(line.quantityReceived)} {line.unitCode}
                          </td>
                          <td className="py-2 px-3">
                            {line.unitCost !== undefined && line.unitCost !== null ? `₹${line.unitCost}` : '—'}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </article>
            );
          })}
        </div>
      )}

      {/* Draft PO Modal */}
      {draftModalOpen && (
        <div
          role="dialog"
          aria-modal="true"
          aria-label={editingPo ? `Edit ${editingPo.poNumber}` : 'New Purchase Order'}
          className="fixed inset-0 z-50 bg-slate-900/50 flex items-center justify-center p-4"
        >
          <form
            onSubmit={handleSaveDraftSubmit}
            className="bg-white rounded-xl border border-slate-200 shadow-xl w-full max-w-2xl p-6 space-y-4 max-h-[90vh] overflow-y-auto"
          >
            <h2 className="text-lg font-semibold text-slate-900">
              {editingPo ? `Edit ${editingPo.poNumber}` : 'New Purchase Order'}
            </h2>

            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
              <label className="block text-sm">
                <span className="text-xs font-medium text-slate-600">PO Number</span>
                <input
                  type="text"
                  required
                  disabled={Boolean(editingPo)}
                  value={poNumber}
                  onChange={(e) => setPoNumber(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm disabled:bg-slate-100"
                />
              </label>

              <label className="block text-sm">
                <span className="text-xs font-medium text-slate-600">Vendor Name</span>
                <input
                  type="text"
                  required
                  value={vendorName}
                  onChange={(e) => setVendorName(e.target.value)}
                  className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
                />
              </label>
            </div>

            <label className="block text-sm">
              <span className="text-xs font-medium text-slate-600">Notes</span>
              <input
                type="text"
                value={poNotes}
                onChange={(e) => setPoNotes(e.target.value)}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-1.5 text-sm"
              />
            </label>

            <div className="space-y-2">
              <div className="flex items-center justify-between">
                <span className="text-sm font-medium text-slate-800">Lines</span>
                <button
                  type="button"
                  onClick={() =>
                    items[0] &&
                    setDraftLines((prev) => [...prev, { itemId: items[0].id, quantityOrdered: '1', unitCost: '0' }])
                  }
                  className="text-xs font-medium text-indigo-600 hover:text-indigo-700 cursor-pointer"
                >
                  + Add line
                </button>
              </div>

              {draftLines.map((line, index) => (
                <div key={index} className="grid grid-cols-1 sm:grid-cols-12 gap-2 items-end">
                  <label className="sm:col-span-6 text-xs">
                    <span className="text-slate-500">Item</span>
                    <select
                      aria-label={`PO line ${index + 1} item`}
                      value={line.itemId}
                      onChange={(e) =>
                        setDraftLines((prev) =>
                          prev.map((row, idx) => (idx === index ? { ...row, itemId: e.target.value } : row)),
                        )
                      }
                      className="mt-1 w-full rounded-lg border border-slate-300 px-2 py-1.5 text-sm"
                    >
                      {items.map((item) => (
                        <option key={item.id} value={item.id}>
                          {item.sku} — {item.name}
                        </option>
                      ))}
                    </select>
                  </label>

                  <label className="sm:col-span-2 text-xs">
                    <span className="text-slate-500">Qty</span>
                    <input
                      type="number"
                      step="any"
                      min="0.001"
                      required
                      aria-label={`PO line ${index + 1} quantity`}
                      value={line.quantityOrdered}
                      onChange={(e) =>
                        setDraftLines((prev) =>
                          prev.map((row, idx) =>
                            idx === index ? { ...row, quantityOrdered: e.target.value } : row,
                          ),
                        )
                      }
                      className="mt-1 w-full rounded-lg border border-slate-300 px-2 py-1.5 text-sm"
                    />
                  </label>

                  <label className="sm:col-span-3 text-xs">
                    <span className="text-slate-500">Unit Cost</span>
                    <input
                      type="number"
                      step="any"
                      min="0"
                      required
                      aria-label={`PO line ${index + 1} unit cost`}
                      value={line.unitCost}
                      onChange={(e) =>
                        setDraftLines((prev) =>
                          prev.map((row, idx) => (idx === index ? { ...row, unitCost: e.target.value } : row)),
                        )
                      }
                      className="mt-1 w-full rounded-lg border border-slate-300 px-2 py-1.5 text-sm"
                    />
                  </label>

                  <button
                    type="button"
                    disabled={draftLines.length <= 1}
                    onClick={() => setDraftLines((prev) => prev.filter((_, idx) => idx !== index))}
                    className="sm:col-span-1 text-xs text-rose-600 py-2 disabled:opacity-30 cursor-pointer"
                  >
                    Del
                  </button>
                </div>
              ))}
            </div>

            <div className="flex justify-end gap-2 pt-2">
              <button
                type="button"
                onClick={() => setDraftModalOpen(false)}
                className="rounded-lg border border-slate-300 px-4 py-2 text-sm text-slate-700 cursor-pointer"
              >
                Cancel
              </button>
              <button
                type="submit"
                disabled={saveDraftMutation.isPending}
                className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
              >
                Save draft
              </button>
            </div>
          </form>
        </div>
      )}

      {/* Goods Receipt Modal */}
      {receiptPo && (
        <div
          role="dialog"
          aria-modal="true"
          aria-label={`Receive goods for ${receiptPo.poNumber}`}
          className="fixed inset-0 z-50 bg-slate-900/50 flex items-center justify-center p-4"
        >
          <form
            onSubmit={handleReceiveSubmit}
            className="bg-white rounded-xl border border-slate-200 shadow-xl w-full max-w-2xl p-6 space-y-4 max-h-[90vh] overflow-y-auto"
          >
            <h2 className="text-lg font-semibold text-slate-900">
              Receive Goods — {receiptPo.poNumber}
            </h2>

            <div className="space-y-4">
              {receiptLines.map((line, index) => (
                <div key={line.lineId} className="rounded-lg border border-slate-200 p-3 space-y-2">
                  <div className="text-sm font-medium text-slate-900">
                    <span className="font-mono text-xs text-slate-500 mr-2">{line.itemSku}</span>
                    {line.itemName} (Remaining: {line.remaining} {line.unitCode})
                  </div>
                  <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
                    <label className="text-xs">
                      <span className="text-slate-600">Quantity Received</span>
                      <input
                        type="number"
                        step="any"
                        min="0"
                        max={line.remaining}
                        aria-label={`Receive qty for ${line.itemSku}`}
                        value={line.quantityReceived}
                        onChange={(e) =>
                          setReceiptLines((prev) =>
                            prev.map((row, idx) =>
                              idx === index ? { ...row, quantityReceived: e.target.value } : row,
                            ),
                          )
                        }
                        className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                      />
                    </label>
                    <label className="text-xs">
                      <span className="text-slate-600">Actual Unit Cost (INR)</span>
                      <input
                        type="number"
                        step="any"
                        min="0"
                        aria-label={`Unit cost for ${line.itemSku}`}
                        value={line.unitCost}
                        onChange={(e) =>
                          setReceiptLines((prev) =>
                            prev.map((row, idx) => (idx === index ? { ...row, unitCost: e.target.value } : row)),
                          )
                        }
                        className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
                      />
                    </label>
                  </div>
                  {line.tracking === 'Serialised' && (
                    <label className="block text-xs">
                      <span className="text-slate-600">
                        Asset Tags (one per unit received, comma or newline separated)
                      </span>
                      <textarea
                        rows={2}
                        aria-label={`Asset tags for ${line.itemSku}`}
                        value={line.assetTagsText}
                        onChange={(e) =>
                          setReceiptLines((prev) =>
                            prev.map((row, idx) =>
                              idx === index ? { ...row, assetTagsText: e.target.value } : row,
                            ),
                          )
                        }
                        className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm font-mono"
                      />
                    </label>
                  )}
                </div>
              ))}
            </div>

            <div className="flex justify-end gap-2 pt-2">
              <button
                type="button"
                onClick={() => setReceiptPo(null)}
                className="rounded-lg border border-slate-300 px-4 py-2 text-sm text-slate-700 cursor-pointer"
              >
                Cancel
              </button>
              <button
                type="submit"
                disabled={receiveMutation.isPending}
                className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
              >
                Confirm receipt
              </button>
            </div>
          </form>
        </div>
      )}
    </section>
  );
}

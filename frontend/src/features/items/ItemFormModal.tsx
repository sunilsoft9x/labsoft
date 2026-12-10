import { FormEvent, useState } from 'react';
import { ApiError, Item, ItemKind, ItemRequest, ItemTracking, UnitInfo } from '../../api/types';
import { formatQuantity, parseQuantityThousandths } from '../../lib/decimal';
import { FlattenedLocation } from '../storage/locationTree';

interface ItemFormModalProps {
  initialItem: Item | null;
  locations: FlattenedLocation[];
  units: UnitInfo[];
  isSubmitting: boolean;
  onClose: () => void;
  onSubmit: (payload: ItemRequest) => Promise<void>;
}

export function ItemFormModal({
  initialItem,
  locations,
  units,
  isSubmitting,
  onClose,
  onSubmit,
}: ItemFormModalProps) {
  const isEditing = initialItem !== null;
  const [sku, setSku] = useState(initialItem?.sku ?? '');
  const [name, setName] = useState(initialItem?.name ?? '');
  const [description, setDescription] = useState(initialItem?.description ?? '');
  const [category, setCategory] = useState(initialItem?.category ?? '');
  const [kind, setKind] = useState<ItemKind>(initialItem?.kind ?? 'Returnable');
  const [tracking, setTracking] = useState<ItemTracking>(initialItem?.tracking ?? 'Bulk');
  const [unitCode, setUnitCode] = useState(initialItem?.unitCode ?? units[0]?.code ?? 'pcs');
  const [locationId, setLocationId] = useState(initialItem?.locationId ?? '');
  const [minThreshold, setMinThreshold] = useState(
    initialItem ? String(initialItem.minThreshold) : '0',
  );
  const [batchNo, setBatchNo] = useState(initialItem?.batchNo ?? '');
  const [expiryDate, setExpiryDate] = useState(initialItem?.expiryDate ?? '');
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const handleTrackingChange = (nextTracking: ItemTracking) => {
    setTracking(nextTracking);
    if (nextTracking === 'Serialised') {
      setKind('Returnable');
      setUnitCode('pcs');
    }
  };

  const handleKindChange = (nextKind: ItemKind) => {
    setKind(nextKind);
    if (nextKind === 'Consumable' && tracking === 'Serialised') {
      setTracking('Bulk');
    }
  };

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    setErrorMessage(null);

    if (!sku.trim() || !name.trim() || !category.trim()) {
      setErrorMessage('SKU, name, and category are required.');
      return;
    }

    const thresholdThousandths = parseQuantityThousandths(minThreshold);
    if (thresholdThousandths === null) {
      setErrorMessage('Minimum threshold must be a non-negative number with up to 3 decimals.');
      return;
    }

    if (tracking === 'Serialised' && (kind !== 'Returnable' || unitCode !== 'pcs')) {
      setErrorMessage('Serialised items must be Returnable with unit pcs.');
      return;
    }

    const effectiveKind = tracking === 'Serialised' ? 'Returnable' : kind;
    const effectiveUnit = tracking === 'Serialised' ? 'pcs' : unitCode;

    // Spread the fetched item on edits so fields managed by other modules (e.g. maxQtyPerStudent)
    // are preserved instead of being stripped or reset to null.
    const payload: ItemRequest = {
      ...(initialItem ?? {}),
      sku: sku.trim(),
      name: name.trim(),
      description: description.trim() ? description.trim() : null,
      category: category.trim(),
      kind: effectiveKind,
      tracking,
      unitCode: effectiveUnit,
      locationId: locationId || null,
      minThreshold: Number(formatQuantity(thresholdThousandths)),
      batchNo: batchNo.trim() ? batchNo.trim() : null,
      expiryDate: expiryDate || null,
    };

    try {
      await onSubmit(payload);
    } catch (error) {
      setErrorMessage(
        error instanceof ApiError
          ? error.message
          : error instanceof Error
            ? error.message
            : 'Failed to save item.',
      );
    }
  };

  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-label={isEditing ? `Edit ${initialItem.name}` : 'Create item'}
      className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 p-4"
    >
      <div className="bg-white rounded-2xl border border-slate-200 shadow-xl max-w-xl w-full max-h-[90vh] overflow-y-auto p-6 space-y-5">
        <div className="flex items-center justify-between gap-4">
          <h2 className="text-lg font-semibold text-slate-900">
            {isEditing ? `Edit Item: ${initialItem.sku}` : 'Add Catalogue Item'}
          </h2>
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg px-2.5 py-1 text-sm text-slate-500 hover:bg-slate-100 cursor-pointer"
          >
            Close
          </button>
        </div>

        {errorMessage && (
          <div
            role="alert"
            className="rounded-lg border border-red-200 bg-red-50 px-3.5 py-2.5 text-sm text-red-800"
          >
            {errorMessage}
          </div>
        )}

        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
            <label className="block text-sm">
              <span className="font-medium text-slate-700">SKU</span>
              <input
                type="text"
                required
                value={sku}
                onChange={(e) => setSku(e.target.value)}
                placeholder="IOT01-SENSOR-01"
                className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>

            <label className="block text-sm">
              <span className="font-medium text-slate-700">Category</span>
              <input
                type="text"
                required
                value={category}
                onChange={(e) => setCategory(e.target.value)}
                placeholder="Sensors"
                className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>
          </div>

          <label className="block text-sm">
            <span className="font-medium text-slate-700">Item Name</span>
            <input
              type="text"
              required
              value={name}
              onChange={(e) => setName(e.target.value)}
              placeholder="DHT22 Temperature Sensor"
              className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
            />
          </label>

          <label className="block text-sm">
            <span className="font-medium text-slate-700">Description</span>
            <textarea
              rows={2}
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
            />
          </label>

          <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
            <label className="block text-sm">
              <span className="font-medium text-slate-700">Tracking</span>
              <select
                value={tracking}
                onChange={(e) => handleTrackingChange(e.target.value as ItemTracking)}
                className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              >
                <option value="Bulk">Bulk</option>
                <option value="Serialised">Serialised</option>
              </select>
            </label>

            <label className="block text-sm">
              <span className="font-medium text-slate-700">Kind</span>
              <select
                value={kind}
                disabled={tracking === 'Serialised'}
                onChange={(e) => handleKindChange(e.target.value as ItemKind)}
                className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm disabled:bg-slate-100 focus:outline-none focus:ring-2 focus:ring-indigo-500"
              >
                <option value="Returnable">Returnable</option>
                <option value="Consumable">Consumable</option>
              </select>
            </label>

            <label className="block text-sm">
              <span className="font-medium text-slate-700">Unit</span>
              <select
                value={unitCode}
                disabled={tracking === 'Serialised'}
                onChange={(e) => setUnitCode(e.target.value)}
                className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm disabled:bg-slate-100 focus:outline-none focus:ring-2 focus:ring-indigo-500"
              >
                {(units.length > 0
                  ? units
                  : [{ code: 'pcs', label: 'pieces', allowsFraction: false }]
                ).map((unit) => (
                  <option key={unit.code} value={unit.code}>
                    {unit.code} ({unit.label})
                  </option>
                ))}
              </select>
            </label>
          </div>

          {tracking === 'Serialised' && (
            <p className="text-xs text-slate-500">
              Serialised items are always Returnable and measured in pieces (pcs).
            </p>
          )}

          <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
            <label className="block text-sm">
              <span className="font-medium text-slate-700">Storage Location</span>
              <select
                value={locationId}
                onChange={(e) => setLocationId(e.target.value)}
                className="mt-1 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              >
                <option value="">Unassigned</option>
                {locations.map((loc) => (
                  <option key={loc.id} value={loc.id}>
                    {loc.path} ({loc.level})
                  </option>
                ))}
              </select>
            </label>

            <label className="block text-sm">
              <span className="font-medium text-slate-700">Min Threshold</span>
              <input
                type="text"
                inputMode="decimal"
                required
                value={minThreshold}
                onChange={(e) => setMinThreshold(e.target.value)}
                className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>
          </div>

          <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
            <label className="block text-sm">
              <span className="font-medium text-slate-700">Batch No</span>
              <input
                type="text"
                value={batchNo}
                onChange={(e) => setBatchNo(e.target.value)}
                className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>

            <label className="block text-sm">
              <span className="font-medium text-slate-700">Expiry Date</span>
              <input
                type="date"
                value={expiryDate}
                onChange={(e) => setExpiryDate(e.target.value)}
                className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
            </label>
          </div>

          <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
            <button
              type="button"
              onClick={onClose}
              className="rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50 cursor-pointer"
            >
              Cancel
            </button>
            <button
              type="submit"
              disabled={isSubmitting}
              className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
            >
              {isSubmitting ? 'Saving...' : isEditing ? 'Save changes' : 'Create item'}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
}

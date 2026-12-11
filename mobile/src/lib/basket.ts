import type { AssetUnit, CreateIssueLineRequest, Item } from '../api/types';
import { isValidQuantity, parseQuantityThousandths } from './decimal';
import { shortQuantity } from './qty';

/** One line of the express-issue basket, built from scans. */
export type BasketLine =
  | { kind: 'bulk'; item: Item; qty: string }
  | { kind: 'asset'; asset: AssetUnit };

export type AddResult = { basket: BasketLine[]; message?: string };

export function addItem(basket: BasketLine[], item: Item): AddResult {
  if (item.tracking === 'Serialised') {
    return { basket, message: `${item.name} is serialised: scan the label on the unit itself.` };
  }
  if (!item.isActive) {
    return { basket, message: `${item.name} is inactive.` };
  }
  const existing = basket.findIndex((line) => line.kind === 'bulk' && line.item.id === item.id);
  if (existing >= 0) {
    // A second scan of the same bulk label adds one more whole unit.
    const line = basket[existing] as Extract<BasketLine, { kind: 'bulk' }>;
    const qty = parseQuantityThousandths(line.qty) ?? 0;
    const next = [...basket];
    next[existing] = { ...line, qty: shortQuantity(qty + 1000) };
    return { basket: next };
  }
  return { basket: [...basket, { kind: 'bulk', item, qty: '1' }] };
}

export function addAsset(basket: BasketLine[], asset: AssetUnit): AddResult {
  if (asset.status !== 'Available') {
    return { basket, message: `${asset.assetTag} is ${asset.status}, not Available.` };
  }
  if (basket.some((line) => line.kind === 'asset' && line.asset.id === asset.id)) {
    return { basket, message: `${asset.assetTag} is already in the basket.` };
  }
  return { basket: [...basket, { kind: 'asset', asset }] };
}

export function setQty(basket: BasketLine[], itemId: string, qty: string): BasketLine[] {
  return basket.map((line) => (line.kind === 'bulk' && line.item.id === itemId ? { ...line, qty } : line));
}

export function removeLine(basket: BasketLine[], index: number): BasketLine[] {
  return basket.filter((_, i) => i !== index);
}

/**
 * Units that allow fractions come from GET /api/units. Until that list loads, every
 * unit is treated as whole numbers; the server checks again either way.
 */
export function basketErrors(basket: BasketLine[], fractionUnits: ReadonlySet<string>): string[] {
  const errors: string[] = [];
  if (basket.length === 0) {
    errors.push('Scan at least one item.');
  }
  for (const line of basket) {
    if (line.kind === 'bulk' && !isValidQuantity(line.qty, fractionUnits.has(line.item.unitCode))) {
      errors.push(`Enter a valid quantity for ${line.item.name}.`);
    }
  }
  return errors;
}

export function toIssueLines(basket: BasketLine[]): CreateIssueLineRequest[] {
  return basket.map((line) =>
    line.kind === 'bulk'
      ? { itemId: line.item.id, qty: Number(line.qty), assetUnitId: null }
      : { itemId: line.asset.itemId, qty: 1, assetUnitId: line.asset.id },
  );
}

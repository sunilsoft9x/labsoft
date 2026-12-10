import type { AssetUnit, Item } from '../api/types';
import { addAsset, addItem, basketErrors, setQty, toIssueLines } from './basket';

const solder = { id: 'solder', name: 'Solder wire', tracking: 'Bulk', isActive: true, unitCode: 'm' } as Item;
const resistor = { id: 'res', name: 'Resistor', tracking: 'Bulk', isActive: true, unitCode: 'pcs' } as Item;
const dsoItem = { id: 'dso', name: 'Oscilloscope', tracking: 'Serialised', isActive: true, unitCode: 'pcs' } as Item;
const dso7 = { id: 'u7', itemId: 'dso', assetTag: 'DSO-0007', status: 'Available', itemName: 'Oscilloscope' } as AssetUnit;
const fractions = new Set(['m']);

describe('express issue basket', () => {
  it('a second scan of a bulk label adds one more', () => {
    let basket = addItem([], resistor).basket;
    basket = addItem(basket, resistor).basket;
    expect(basket).toEqual([{ kind: 'bulk', item: resistor, qty: '2' }]);
  });

  it('serialised items must be scanned by unit, and each unit only once', () => {
    expect(addItem([], dsoItem).message).toMatch(/serialised/);
    const once = addAsset([], dso7).basket;
    expect(addAsset(once, dso7).message).toMatch(/already/);
    expect(addAsset([], { ...dso7, status: 'Issued' }).message).toMatch(/not Available/);
  });

  it('validates quantities against the unit (fractions only where the unit allows)', () => {
    let basket = addItem(addItem([], solder).basket, resistor).basket;
    basket = setQty(setQty(basket, 'solder', '10.5'), 'res', '1.5');
    expect(basketErrors(basket, fractions)).toEqual(['Enter a valid quantity for Resistor.']);
    expect(basketErrors([], fractions)).toEqual(['Scan at least one item.']);
  });

  it('builds the API lines', () => {
    const basket = addAsset(setQty(addItem([], solder).basket, 'solder', '10'), dso7).basket;
    expect(toIssueLines(basket)).toEqual([
      { itemId: 'solder', qty: 10, assetUnitId: null },
      { itemId: 'dso', qty: 1, assetUnitId: 'u7' },
    ]);
  });
});

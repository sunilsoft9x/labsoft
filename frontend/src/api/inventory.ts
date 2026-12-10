import { apiRequest } from './client';
import {
  AssetUnit,
  Item,
  ItemRequest,
  StockLedgerEntry,
  StorageLocation,
  StorageLocationRequest,
  UnitInfo,
} from './types';

export function listUnits(): Promise<UnitInfo[]> {
  return apiRequest<UnitInfo[]>('/units');
}

export function listItems(
  labId: string,
  params?: { search?: string; locationId?: string },
): Promise<Item[]> {
  const query = new URLSearchParams();
  if (params?.search?.trim()) {
    query.set('search', params.search.trim());
  }
  if (params?.locationId) {
    query.set('locationId', params.locationId);
  }
  const suffix = query.toString() ? `?${query.toString()}` : '';
  return apiRequest<Item[]>(`/labs/${encodeURIComponent(labId)}/items${suffix}`);
}

export function getItem(labId: string, itemId: string): Promise<Item> {
  return apiRequest<Item>(
    `/labs/${encodeURIComponent(labId)}/items/${encodeURIComponent(itemId)}`,
  );
}

export function createItem(labId: string, body: ItemRequest): Promise<Item> {
  return apiRequest<Item>(`/labs/${encodeURIComponent(labId)}/items`, {
    method: 'POST',
    body,
  });
}

export function updateItem(labId: string, itemId: string, body: ItemRequest): Promise<Item> {
  return apiRequest<Item>(
    `/labs/${encodeURIComponent(labId)}/items/${encodeURIComponent(itemId)}`,
    {
      method: 'PUT',
      body,
    },
  );
}

export function getItemLedger(labId: string, itemId: string): Promise<StockLedgerEntry[]> {
  return apiRequest<StockLedgerEntry[]>(
    `/labs/${encodeURIComponent(labId)}/items/${encodeURIComponent(itemId)}/ledger`,
  );
}

export function getItemAssets(labId: string, itemId: string): Promise<AssetUnit[]> {
  return apiRequest<AssetUnit[]>(
    `/labs/${encodeURIComponent(labId)}/items/${encodeURIComponent(itemId)}/assets`,
  );
}

export function listLocations(labId: string): Promise<StorageLocation[]> {
  return apiRequest<StorageLocation[]>(`/labs/${encodeURIComponent(labId)}/locations`);
}

export function createLocation(
  labId: string,
  body: StorageLocationRequest,
): Promise<StorageLocation> {
  return apiRequest<StorageLocation>(`/labs/${encodeURIComponent(labId)}/locations`, {
    method: 'POST',
    body,
  });
}

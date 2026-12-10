import { apiRequest } from './client';
import {
  AssetUnit,
  HourlyIssueRequest,
  IssueResult,
  Item,
  ItemRequest,
  LabCourseMapping,
  LabIssue,
  LabSettings,
  LineResult,
  ReturnIssueLineRequest,
  ScanResult,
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

export function scanCode(labId: string, code: string): Promise<ScanResult> {
  return apiRequest<ScanResult>(
    `/labs/${encodeURIComponent(labId)}/scan/${encodeURIComponent(code)}`,
  );
}

export function listLabCourses(labId: string): Promise<LabCourseMapping[]> {
  return apiRequest<LabCourseMapping[]>(`/labs/${encodeURIComponent(labId)}/courses`);
}

export function getLabSettings(labId: string): Promise<LabSettings> {
  return apiRequest<LabSettings>(`/labs/${encodeURIComponent(labId)}/settings`);
}

export function createHourlyIssue(
  labId: string,
  body: HourlyIssueRequest,
  idempotencyKey: string,
): Promise<IssueResult> {
  return apiRequest<IssueResult>(`/labs/${encodeURIComponent(labId)}/issues`, {
    method: 'POST',
    body,
    idempotencyKey,
  });
}

export function listLabIssues(
  labId: string,
  params?: {
    status?: string;
    studentId?: string;
    itemId?: string;
    assetUnitId?: string;
    limit?: number;
  },
): Promise<LabIssue[]> {
  const query = new URLSearchParams();
  if (params?.status) {
    query.set('status', params.status);
  }
  if (params?.studentId) {
    query.set('studentId', params.studentId);
  }
  if (params?.itemId) {
    query.set('itemId', params.itemId);
  }
  if (params?.assetUnitId) {
    query.set('assetUnitId', params.assetUnitId);
  }
  if (params?.limit !== undefined) {
    query.set('limit', String(params.limit));
  }
  const suffix = query.toString() ? `?${query.toString()}` : '';
  return apiRequest<LabIssue[]>(`/labs/${encodeURIComponent(labId)}/issues${suffix}`);
}

export function returnIssueLine(
  lineId: string,
  body: ReturnIssueLineRequest,
  idempotencyKey: string,
): Promise<LineResult> {
  return apiRequest<LineResult>(`/issue-lines/${encodeURIComponent(lineId)}/return`, {
    method: 'POST',
    body,
    idempotencyKey,
  });
}

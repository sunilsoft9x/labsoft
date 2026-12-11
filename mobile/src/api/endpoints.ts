import type { ApiClient } from './client';
import type {
  HourlyIssueRequest,
  IssueResult,
  Item,
  LabCourseMapping,
  LabIssue,
  LineResult,
  MeResponse,
  ScanResult,
  StocktakeDetail,
  StudentLookup,
  UnitInfo,
} from './types';

const enc = encodeURIComponent;

export interface StocktakeDraftRequest {
  locationId: string | null;
  notes: string | null;
  lines: Array<{ itemId: string; countedQty?: number | null; assetUnitIds?: string[] | null }>;
}

export type LabelFormat = '50x25' | 'a4';

export function labsoftApi(client: ApiClient) {
  return {
    me: () => client.request<MeResponse>('/me'),
    scan: (labId: string, code: string) => client.request<ScanResult>(`/labs/${enc(labId)}/scan/${enc(code)}`),
    units: () => client.request<UnitInfo[]>('/units'),
    items: (labId: string) => client.request<Item[]>(`/labs/${enc(labId)}/items`),
    courses: (labId: string) => client.request<LabCourseMapping[]>(`/labs/${enc(labId)}/courses`),
    lookupStudent: (roll: string) => client.request<StudentLookup>(`/students/lookup?roll=${enc(roll)}`),
    openIssuesForStudent: (labId: string, studentId: string) =>
      client.request<LabIssue[]>(`/labs/${enc(labId)}/issues?status=open&studentId=${enc(studentId)}`),
    createHourlyIssue: (labId: string, body: HourlyIssueRequest, idempotencyKey: string) =>
      client.request<IssueResult>(`/labs/${enc(labId)}/issues`, { method: 'POST', body, idempotencyKey }),
    returnLine: (lineId: string, qtyReturned: number, idempotencyKey: string) =>
      client.request<LineResult>(`/issue-lines/${enc(lineId)}/return`, {
        method: 'POST',
        body: { qtyReturned },
        idempotencyKey,
      }),
    createStocktakeDraft: (labId: string, body: StocktakeDraftRequest, idempotencyKey: string) =>
      client.request<StocktakeDetail>(`/labs/${enc(labId)}/stocktakes`, { method: 'POST', body, idempotencyKey }),
    labelsPdf: (
      body: { itemIds?: string[]; assetIds?: string[]; locationIds?: string[]; format: LabelFormat },
      idempotencyKey: string,
    ) => client.request<Uint8Array>('/labels', { method: 'POST', body, idempotencyKey, binary: true }),
  };
}

export type LabsoftApi = ReturnType<typeof labsoftApi>;

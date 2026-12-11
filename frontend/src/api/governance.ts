import { apiRequest, fetchExportJobResult, ExportDownloadResult } from './client';
import {
  Course,
  BackupDestinationStatus,
  DaysIssueRequest,
  Department,
  GoodsReceiptLineInput,
  Lab,
  LabCourseMapping,
  LabIncident,
  LabMergeResult,
  LabSettings,
  LabStaffMember,
  PermissionOverride,
  PurchaseOrder,
  PurchaseOrderLineInput,
  ReportExportSummary,
  ReportFilters,
  ReportResponse,
  ReportType,
  StaffUser,
  StocktakeApplyResult,
  StocktakeDetail,
  StocktakeSummary,
  StudentRegistryStatus,
} from './types';

// --- Approvals (Days requests, incidents, PO approvals) ---

export function listLabIssueRequests(labId: string, status = 'Requested'): Promise<DaysIssueRequest[]> {
  const query = new URLSearchParams({ status });
  return apiRequest<DaysIssueRequest[]>(`/labs/${encodeURIComponent(labId)}/issue-requests?${query}`);
}

export function approveIssueRequest(issueId: string, idempotencyKey?: string): Promise<void> {
  return apiRequest<void>(`/issue-requests/${encodeURIComponent(issueId)}/approve`, {
    method: 'POST',
    idempotencyKey,
  });
}

export function rejectIssueRequest(issueId: string, idempotencyKey?: string): Promise<void> {
  return apiRequest<void>(`/issue-requests/${encodeURIComponent(issueId)}/reject`, {
    method: 'POST',
    idempotencyKey,
  });
}

export function cancelIssueRequest(issueId: string): Promise<void> {
  return apiRequest<void>(`/issue-requests/${encodeURIComponent(issueId)}/cancel`, {
    method: 'POST',
  });
}

export function listLabIncidents(labId: string, status = 'Reported'): Promise<LabIncident[]> {
  const query = new URLSearchParams({ status });
  return apiRequest<LabIncident[]>(`/labs/${encodeURIComponent(labId)}/incidents?${query}`);
}

export function decideIncident(
  incidentId: string,
  body: { decision: 'WriteOff' | 'Recovered' | 'Reject'; notes: string | null },
  idempotencyKey?: string,
): Promise<{ id: string; status: string }> {
  return apiRequest<{ id: string; status: string }>(`/incidents/${encodeURIComponent(incidentId)}/decision`, {
    method: 'POST',
    body,
    idempotencyKey,
  });
}

// --- Purchase Orders ---

export function listPurchaseOrders(labId: string, status = 'all'): Promise<PurchaseOrder[]> {
  const query = new URLSearchParams({ status });
  return apiRequest<PurchaseOrder[]>(`/labs/${encodeURIComponent(labId)}/purchase-orders?${query}`);
}

export function createPurchaseOrder(
  labId: string,
  body: { poNumber: string; vendorName: string; notes: string | null; lines: PurchaseOrderLineInput[] },
  idempotencyKey?: string,
): Promise<{ id: string; status: string }> {
  return apiRequest<{ id: string; status: string }>(`/labs/${encodeURIComponent(labId)}/purchase-orders`, {
    method: 'POST',
    body,
    idempotencyKey,
  });
}

export function updatePurchaseOrderDraft(
  poId: string,
  body: { vendorName: string; notes: string | null; lines: PurchaseOrderLineInput[] },
): Promise<void> {
  return apiRequest<void>(`/purchase-orders/${encodeURIComponent(poId)}`, {
    method: 'PUT',
    body,
  });
}

export function submitPurchaseOrder(poId: string): Promise<void> {
  return apiRequest<void>(`/purchase-orders/${encodeURIComponent(poId)}/request`, {
    method: 'POST',
  });
}

export function approvePurchaseOrder(poId: string, idempotencyKey?: string): Promise<void> {
  return apiRequest<void>(`/purchase-orders/${encodeURIComponent(poId)}/approve`, {
    method: 'POST',
    idempotencyKey,
  });
}

export function receivePurchaseOrder(
  poId: string,
  body: { lines: GoodsReceiptLineInput[] },
  idempotencyKey?: string,
): Promise<{ id: string; status: string }> {
  return apiRequest<{ id: string; status: string }>(`/purchase-orders/${encodeURIComponent(poId)}/receipts`, {
    method: 'POST',
    body,
    idempotencyKey,
  });
}

// --- Stocktake ---

export function listStocktakes(labId: string, status?: string): Promise<StocktakeSummary[]> {
  const suffix = status ? `?${new URLSearchParams({ status })}` : '';
  return apiRequest<StocktakeSummary[]>(`/labs/${encodeURIComponent(labId)}/stocktakes${suffix}`);
}

export function getStocktake(stocktakeId: string): Promise<StocktakeDetail> {
  return apiRequest<StocktakeDetail>(`/stocktakes/${encodeURIComponent(stocktakeId)}`);
}

export function createStocktake(
  labId: string,
  body: {
    locationId: string | null;
    notes: string | null;
    lines: Array<{ itemId: string; countedQty?: number | null; assetUnitIds?: string[] | null }>;
  },
  idempotencyKey?: string,
): Promise<StocktakeDetail> {
  return apiRequest<StocktakeDetail>(`/labs/${encodeURIComponent(labId)}/stocktakes`, {
    method: 'POST',
    body,
    idempotencyKey,
  });
}

export function applyStocktake(
  stocktakeId: string,
  reason: string,
  idempotencyKey?: string,
): Promise<StocktakeApplyResult> {
  return apiRequest<StocktakeApplyResult>(`/stocktakes/${encodeURIComponent(stocktakeId)}/apply`, {
    method: 'POST',
    body: { reason },
    idempotencyKey,
  });
}

export function cancelStocktake(stocktakeId: string): Promise<void> {
  return apiRequest<void>(`/stocktakes/${encodeURIComponent(stocktakeId)}/cancel`, {
    method: 'POST',
  });
}

// --- Reports & Exports ---

function buildReportQuery(filters: ReportFilters): string {
  const query = new URLSearchParams();
  if (filters.departmentId) query.set('departmentId', filters.departmentId);
  if (filters.labId) query.set('labId', filters.labId);
  if (filters.courseId) query.set('courseId', filters.courseId);
  if (filters.itemId) query.set('itemId', filters.itemId);
  if (filters.category?.trim()) query.set('category', filters.category.trim());
  if (filters.from) query.set('from', filters.from);
  if (filters.to) query.set('to', filters.to);
  if (filters.session) query.set('session', filters.session);
  if (filters.academicYear?.trim()) query.set('academicYear', filters.academicYear.trim());
  const text = query.toString();
  return text ? `?${text}` : '';
}

export function previewReport(type: ReportType, filters: ReportFilters): Promise<ReportResponse> {
  return apiRequest<ReportResponse>(`/reports/${encodeURIComponent(type)}${buildReportQuery(filters)}`);
}

export function queueReportExport(
  type: ReportType,
  format: 'xlsx' | 'pdf',
  filters: ReportFilters,
): Promise<ReportExportSummary> {
  return apiRequest<ReportExportSummary>(`/reports/${encodeURIComponent(type)}/exports`, {
    method: 'POST',
    body: { format, filters },
  });
}

export function listReportExports(): Promise<ReportExportSummary[]> {
  return apiRequest<ReportExportSummary[]>('/exports');
}

export function pollOrDownloadExport(jobId: string): Promise<ExportDownloadResult> {
  return fetchExportJobResult(jobId);
}

// --- Settings, Staff & Overrides, Absence, Lab Lifecycle ---

export function updateLabSettings(
  labId: string,
  body: Omit<LabSettings, 'labId'>,
): Promise<LabSettings> {
  return apiRequest<LabSettings>(`/labs/${encodeURIComponent(labId)}/settings`, {
    method: 'PUT',
    body,
  });
}

export function listLabStaff(labId: string): Promise<LabStaffMember[]> {
  return apiRequest<LabStaffMember[]>(`/labs/${encodeURIComponent(labId)}/staff`);
}

export function upsertLabStaff(
  labId: string,
  userId: string,
  body: { role: string; overrides: PermissionOverride[] },
): Promise<LabStaffMember> {
  return apiRequest<LabStaffMember>(
    `/labs/${encodeURIComponent(labId)}/staff/${encodeURIComponent(userId)}`,
    { method: 'PUT', body },
  );
}

export function removeLabStaff(labId: string, userId: string): Promise<void> {
  return apiRequest<void>(
    `/labs/${encodeURIComponent(labId)}/staff/${encodeURIComponent(userId)}`,
    { method: 'DELETE' },
  );
}

export function setInchargeAbsence(labId: string, userId: string, untilIso: string | null): Promise<void> {
  return apiRequest<void>(
    `/labs/${encodeURIComponent(labId)}/staff/${encodeURIComponent(userId)}/absence`,
    { method: 'PUT', body: { until: untilIso } },
  );
}

export function transferStock(body: {
  fromItemId: string;
  toLabId: string;
  qty?: number | null;
  assetUnitId?: string | null;
  reason: string;
}, idempotencyKey?: string): Promise<{ id: string }> {
  return apiRequest<{ id: string }>('/transfers', { method: 'POST', body, idempotencyKey });
}

export function writeOffShelfStock(
  labId: string,
  itemId: string,
  body: { qty?: number | null; assetUnitIds?: string[] | null; reason: string },
  idempotencyKey?: string,
): Promise<void> {
  return apiRequest<void>(
    `/labs/${encodeURIComponent(labId)}/items/${encodeURIComponent(itemId)}/shelf-writeoffs`,
    { method: 'POST', body, idempotencyKey },
  );
}

// --- Organization & Admin ---

export function listDepartments(includeArchived = false): Promise<Department[]> {
  return apiRequest<Department[]>(`/departments${includeArchived ? '?includeArchived=true' : ''}`);
}

export function createDepartment(body: {
  code: string;
  name: string;
  hodEmail: string | null;
  writeoffEscalationValue: number | null;
}): Promise<Department> {
  return apiRequest<Department>('/departments', { method: 'POST', body });
}

export function updateDepartment(
  id: string,
  body: {
    code: string;
    name: string;
    hodEmail: string | null;
    writeoffEscalationValue: number | null;
  },
): Promise<Department> {
  return apiRequest<Department>(`/departments/${encodeURIComponent(id)}`, { method: 'PUT', body });
}

export function archiveDepartment(id: string): Promise<Department> {
  return apiRequest<Department>(`/departments/${encodeURIComponent(id)}/archive`, { method: 'POST' });
}

export function appointDepartmentHead(departmentId: string, userId: string): Promise<void> {
  return apiRequest<void>(
    `/departments/${encodeURIComponent(departmentId)}/heads/${encodeURIComponent(userId)}`,
    { method: 'PUT' },
  );
}

export function removeDepartmentHead(departmentId: string, userId: string): Promise<void> {
  return apiRequest<void>(
    `/departments/${encodeURIComponent(departmentId)}/heads/${encodeURIComponent(userId)}`,
    { method: 'DELETE' },
  );
}

export function listDepartmentLabs(departmentId: string, includeArchived = false): Promise<Lab[]> {
  return apiRequest<Lab[]>(
    `/departments/${encodeURIComponent(departmentId)}/labs${includeArchived ? '?includeArchived=true' : ''}`,
  );
}

export function createLab(
  departmentId: string,
  body: { code: string; shortCode: string; name: string; description: string | null; location: string },
): Promise<Lab> {
  return apiRequest<Lab>(`/departments/${encodeURIComponent(departmentId)}/labs`, {
    method: 'POST',
    body,
  });
}

export function updateLab(
  departmentId: string,
  labId: string,
  body: { code: string; shortCode: string; name: string; description: string | null; location: string },
): Promise<Lab> {
  return apiRequest<Lab>(
    `/departments/${encodeURIComponent(departmentId)}/labs/${encodeURIComponent(labId)}`,
    { method: 'PUT', body },
  );
}

export function moveLabToDepartment(labId: string, departmentId: string): Promise<Lab> {
  return apiRequest<Lab>(
    `/labs/${encodeURIComponent(labId)}/move-to/${encodeURIComponent(departmentId)}`,
    { method: 'POST' },
  );
}

export function archiveLab(
  labId: string,
  body?: { disposal?: 'transfer' | 'writeoff'; targetLabId?: string | null; reason?: string | null },
): Promise<Lab> {
  return apiRequest<Lab>(`/labs/${encodeURIComponent(labId)}/archive`, {
    method: 'POST',
    body,
  });
}

export function mergeLab(labId: string, targetLabId: string): Promise<LabMergeResult> {
  return apiRequest<LabMergeResult>(
    `/labs/${encodeURIComponent(labId)}/merge-into/${encodeURIComponent(targetLabId)}`,
    { method: 'POST' },
  );
}

export function listDepartmentCourses(departmentId: string): Promise<Course[]> {
  return apiRequest<Course[]>(`/departments/${encodeURIComponent(departmentId)}/courses`);
}

export function createCourse(
  departmentId: string,
  body: { courseCode: string; courseName: string; vertical: string },
): Promise<Course> {
  return apiRequest<Course>(`/departments/${encodeURIComponent(departmentId)}/courses`, {
    method: 'POST',
    body,
  });
}

export function updateCourse(
  departmentId: string,
  courseId: string,
  body: { courseCode: string; courseName: string; vertical: string },
): Promise<Course> {
  return apiRequest<Course>(
    `/departments/${encodeURIComponent(departmentId)}/courses/${encodeURIComponent(courseId)}`,
    { method: 'PUT', body },
  );
}

export function deactivateCourse(departmentId: string, courseId: string): Promise<Course> {
  return apiRequest<Course>(
    `/departments/${encodeURIComponent(departmentId)}/courses/${encodeURIComponent(courseId)}/deactivate`,
    { method: 'POST' },
  );
}

export function putLabCourseMapping(
  labId: string,
  courseId: string,
  isPrimary: boolean,
): Promise<LabCourseMapping> {
  return apiRequest<LabCourseMapping>(
    `/labs/${encodeURIComponent(labId)}/courses/${encodeURIComponent(courseId)}`,
    { method: 'PUT', body: { isPrimary } },
  );
}

export function deleteLabCourseMapping(labId: string, courseId: string): Promise<void> {
  return apiRequest<void>(
    `/labs/${encodeURIComponent(labId)}/courses/${encodeURIComponent(courseId)}`,
    { method: 'DELETE' },
  );
}

export function listStaffUsers(): Promise<StaffUser[]> {
  return apiRequest<StaffUser[]>('/staff');
}

export function createStaffUser(body: {
  email: string;
  fullName: string;
  isSuperAdmin: boolean;
  isAdmin?: boolean;
}): Promise<StaffUser> {
  return apiRequest<StaffUser>('/staff', { method: 'POST', body });
}

export function updateStaffUser(
  userId: string,
  body: { fullName: string; isSuperAdmin: boolean; isActive: boolean; isAdmin?: boolean },
): Promise<StaffUser> {
  return apiRequest<StaffUser>(`/staff/${encodeURIComponent(userId)}`, { method: 'PUT', body });
}

export function getStudentRegistryStatus(): Promise<StudentRegistryStatus> {
  return apiRequest<StudentRegistryStatus>('/admin/registry-status');
}

export function getBackupDestinationStatuses(): Promise<BackupDestinationStatus[]> {
  return apiRequest<BackupDestinationStatus[]>('/admin/backup-status');
}

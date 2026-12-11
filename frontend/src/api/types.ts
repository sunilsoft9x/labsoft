export type UserKind = 'staff' | 'student';

export type PermissionMode = 'full' | 'fallback' | 'view';

export interface MeLab {
  id: string;
  name: string;
  departmentId: string;
  inchargeAvailable: boolean;
  permissions: Record<string, PermissionMode>;
  /** The caller's own role in this lab (LabIncharge, LabInstructor, LabAttendant); absent for SuperAdmin or Department Head access. */
  role?: string | null;
}

export interface MeResponse {
  id: string;
  kind: UserKind;
  email: string;
  name: string;
  isSuperAdmin: boolean;
  /** University-wide Admin (Spec 3.1 item 1a): registry CSV imports only. */
  isAdmin?: boolean;
  labs: MeLab[];
}

export interface AntiforgeryResponse {
  requestToken: string;
}

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  errors?: Record<string, string[]>;
  itemId?: string;
  itemName?: string;
  limit?: number | string;
  outstanding?: number | string;
  [key: string]: unknown;
}

export class ApiError extends Error {
  readonly status: number;
  readonly problem?: ProblemDetails;

  constructor(status: number, message: string, problem?: ProblemDetails) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }
}

export type ItemKind = 'Consumable' | 'Returnable';
export type ItemTracking = 'Bulk' | 'Serialised';
export type StorageLocationLevel = 'Almirah' | 'Shelf' | 'Box';

export interface UnitInfo {
  code: string;
  label: string;
  allowsFraction: boolean;
}

export interface Item {
  id: string;
  labId: string;
  sku: string;
  name: string;
  description: string | null;
  category: string;
  kind: ItemKind;
  tracking: ItemTracking;
  unitCode: string;
  locationId: string | null;
  totalQty: number | string;
  availableQty: number | string;
  minThreshold: number | string;
  averageUnitCost?: number | string | null;
  batchNo: string | null;
  expiryDate: string | null;
  isActive: boolean;
  [key: string]: unknown;
}

export interface ItemRequest {
  sku: string;
  name: string;
  description: string | null;
  category: string;
  kind: ItemKind;
  tracking: ItemTracking;
  unitCode: string;
  locationId: string | null;
  minThreshold: number;
  batchNo: string | null;
  expiryDate: string | null;
  [key: string]: unknown;
}

export interface StorageLocation {
  id: string;
  labId: string;
  level: StorageLocationLevel;
  parentId: string | null;
  code: string;
  description: string | null;
  children: StorageLocation[];
}

export interface StorageLocationRequest {
  level: StorageLocationLevel;
  parentId: string | null;
  code: string;
  description: string | null;
}

export interface StockLedgerEntry {
  sequence: number;
  labId: string;
  itemId: string;
  assetUnitId: string | null;
  assetTag: string | null;
  action: string;
  deltaTotal: number | string;
  deltaAvailable: number | string;
  totalAfter: number | string;
  availableAfter: number | string;
  referenceType: string;
  referenceId: string;
  actorId: string | null;
  actorName: string | null;
  notes: string | null;
  createdAt: string;
}

export interface AssetUnit {
  id: string;
  itemId: string;
  labId: string;
  assetTag: string;
  serialNo: string | null;
  status: string;
  itemSku: string;
  itemName: string;
  acquisitionCost?: number | string | null;
}

export interface StudentHold {
  labId: string | null;
  reason: number | string;
  placedAt: string;
}

export interface StudentNotifyPrefs {
  predue: boolean;
  receipts: boolean;
}

export interface StudentProfile {
  id: string;
  rollNo: string;
  email: string;
  fullName: string;
  program: string;
  batch: string;
  semester: number | null;
  phone: string | null;
  notifyPrefs: StudentNotifyPrefs;
  activeHolds: StudentHold[];
}

export interface StudentProfilePatch {
  phone?: string | null;
  notifyPrefs?: Partial<StudentNotifyPrefs>;
}

export interface StudentIssueLine {
  id: string;
  itemId: string;
  itemSku: string;
  itemName: string;
  unitCode: string;
  kind: ItemKind;
  tracking: ItemTracking;
  assetUnitId: string | null;
  assetTag: string | null;
  quantityIssued: number | string;
  quantityReturned: number | string;
  quantityConsumed: number | string;
  quantityIncident: number | string;
  lineStatus: string;
}

export interface StudentIssue {
  id: string;
  referenceNumber: number;
  labId: string;
  labName: string;
  issueType: 'Hourly' | 'Days';
  status: string;
  purpose: string | null;
  requestedAt: string | null;
  approvedAt: string | null;
  issuedAt: string | null;
  dueAt: string | null;
  closedAt: string | null;
  lines: StudentIssueLine[];
}

export type IdentificationMethod = 'IdCardScan' | 'RollNoTyped';

export interface StudentScan {
  id: string;
  rollNo: string;
  fullName: string;
  program: string;
  batch: string;
}

export type ScanResult =
  | { type: 'item'; item: Item }
  | { type: 'asset'; assetUnit: AssetUnit }
  | { type: 'location'; location: StorageLocation }
  | { type: 'student'; student: StudentScan };

export interface StudentOpenIssue {
  id: string;
  referenceNumber: number;
  type: number | string;
  status: number | string;
  issuedAt: string | null;
  dueAt: string | null;
}

export interface StudentLookup {
  id: string;
  rollNo: string;
  fullName: string;
  email: string;
  program: string;
  batch: string;
  semester: number | null;
  activeHolds: StudentHold[];
  openIssues: StudentOpenIssue[];
}

export interface LabCourseMapping {
  labId: string;
  courseId: string;
  isPrimary: boolean;
  courseCode?: string | null;
  courseName?: string | null;
  isActive?: boolean;
}

export interface LabSettings {
  labId: string | null;
  hourlyDefaultMin: number;
  hourlyMaxExtensionMin: number;
  daysDefault: number;
  daysMax: number;
  openTime: string;
  closeTime: string;
  workingDays: number[];
}

export interface CreateIssueLineRequest {
  itemId: string;
  qty: number;
  assetUnitId: string | null;
}

export interface HourlyIssueRequest {
  studentId: string;
  courseId: string | null;
  identificationMethod: IdentificationMethod;
  durationMinutes: number | null;
  purpose: string | null;
  lines: CreateIssueLineRequest[];
}

export interface IssueResult {
  id: string;
  referenceNumber: number;
  dueAt: string;
}

export interface LabIssueLine {
  id: string;
  itemId: string;
  itemSku: string;
  itemName: string;
  unitCode: string;
  allowsFraction: boolean;
  kind: ItemKind;
  tracking: ItemTracking;
  assetUnitId: string | null;
  assetTag: string | null;
  quantityIssued: number | string;
  quantityReturned: number | string;
  quantityConsumed: number | string;
  quantityIncident: number | string;
  lineStatus: string;
}

export interface LabIssue {
  id: string;
  referenceNumber: number;
  labId: string;
  studentId: string;
  studentRollNo: string;
  studentFullName: string;
  studentProgram: string;
  studentBatch: string;
  issueType: 'Hourly' | 'Days';
  status: string;
  purpose: string | null;
  issuedAt: string | null;
  dueAt: string | null;
  closedAt: string | null;
  lines: LabIssueLine[];
}

export interface ReturnIssueLineRequest {
  qtyReturned: number;
}

export interface LineResult {
  id: string;
  issueId: string;
  quantityIssued: number | string;
  quantityReturned: number | string;
  quantityConsumed: number | string;
  quantityIncident: number | string;
  lineStatus: number | string;
  issueStatus: number | string;
  totalQty: number | string;
  availableQty: number | string;
}

export interface DaysIssueRequestLine {
  id: string;
  itemId: string;
  itemSku: string;
  itemName: string;
  unitCode: string;
  allowsFraction: boolean;
  tracking: ItemTracking;
  quantityRequested: number | string;
  availableQty: number | string;
}

export interface DaysIssueRequest {
  id: string;
  referenceNumber: number;
  labId: string;
  studentId: string;
  studentRollNo: string;
  studentFullName: string;
  studentProgram: string;
  studentBatch: string;
  courseId: string | null;
  status: string;
  durationDays: number;
  purpose: string | null;
  projectGuideEmail: string | null;
  requestedBy: string | null;
  requestedByName: string | null;
  requestedAt: string | null;
  approvedBy: string | null;
  approvedByName: string | null;
  approvedAt: string | null;
  isFallback: boolean;
  requestEditorIds: string[];
  lines: DaysIssueRequestLine[];
}

export interface LabIncident {
  id: string;
  labId: string;
  issueLineId: string;
  issueId: string;
  issueReferenceNumber: number;
  itemId: string;
  itemSku: string;
  itemName: string;
  unitCode: string;
  assetUnitId: string | null;
  assetTag: string | null;
  studentRollNo: string;
  studentFullName: string;
  type: string;
  quantity: number | string;
  notes: string;
  status: string;
  reportedBy: string;
  reportedByName: string | null;
  reportedAt: string;
  decidedBy: string | null;
  decidedByName: string | null;
  decidedAt: string | null;
  decisionNotes: string | null;
  estimatedValue?: number | string | null;
}

export interface PurchaseOrderLine {
  id: string;
  itemId: string;
  itemSku: string;
  itemName: string;
  unitCode: string;
  tracking: ItemTracking;
  allowsFraction: boolean;
  quantityOrdered: number | string;
  quantityReceived: number | string;
  unitCost?: number | string | null;
}

export interface PurchaseOrder {
  id: string;
  labId: string;
  poNumber: string;
  vendorName: string;
  status: 'Draft' | 'Requested' | 'Approved' | 'PartiallyReceived' | 'Received' | 'Cancelled' | string;
  requestedBy: string;
  requestedByName: string | null;
  approvedBy: string | null;
  approvedByName: string | null;
  approvedAt: string | null;
  notes: string | null;
  createdAt: string;
  lines: PurchaseOrderLine[];
}

export interface PurchaseOrderLineInput {
  itemId: string;
  quantityOrdered: number;
  unitCost: number;
}

export interface GoodsReceiptLineInput {
  lineId: string;
  quantityReceived: number;
  unitCost: number;
  assetTags?: string[];
}

export interface StocktakeSummary {
  id: string;
  labId: string;
  locationId: string | null;
  status: 'Draft' | 'Applied' | 'Cancelled' | string;
  countedBy: string;
  countedAt: string;
  appliedBy: string | null;
  appliedAt: string | null;
  reason: string | null;
  notes: string | null;
}

export interface StocktakeLine {
  itemId: string;
  sku: string;
  name: string;
  countedQty: number | string;
  expectedAvailable: number | string;
  delta: number | string;
  currentAvailable: number | string;
  movedSinceCount: boolean;
  assetUnitIds: string[];
}

export interface StocktakeDetail {
  stocktake: StocktakeSummary;
  lines: StocktakeLine[];
}

export interface StocktakeApplyResult {
  stocktake: StocktakeSummary;
  adjustments: Array<{
    itemId: string;
    sku: string;
    expected: number | string;
    counted: number | string;
    applied: number | string;
    assetUnitIds: string[];
  }>;
  warnings: Array<{
    itemId: string;
    sku: string;
    assetUnitId: string;
    assetTag: string;
    status: string;
  }>;
}

export type ReportType =
  | 'stock-register'
  | 'item-ledger'
  | 'defaulters'
  | 'consumption'
  | 'incidents'
  | 'procurement';

export interface ReportFilters {
  departmentId?: string;
  labId?: string;
  courseId?: string;
  itemId?: string;
  category?: string;
  from?: string;
  to?: string;
  session?: 'Odd' | 'Even';
  academicYear?: string;
}

export interface ReportResponse {
  type: ReportType | string;
  columns: string[];
  rows: Array<Record<string, unknown>>;
}

export interface ReportExportSummary {
  id: string;
  reportType: string;
  format: 'xlsx' | 'pdf' | string;
  status: 'Pending' | 'Running' | 'Completed' | 'Failed' | string;
  createdAt?: string;
  completedAt?: string | null;
}

export interface Department {
  id: string;
  code: string;
  name: string;
  hodEmail: string | null;
  writeoffEscalationValue: number | string | null;
  status: 'Active' | 'Archived' | string;
}

export interface Lab {
  id: string;
  departmentId: string;
  code: string;
  shortCode: string;
  name: string;
  description: string | null;
  location: string;
  status: 'Active' | 'Archived' | string;
}

export interface Course {
  id: string;
  departmentId: string;
  courseCode: string;
  courseName: string;
  vertical: string;
  isActive: boolean;
}

export type LabRole = 'LabIncharge' | 'LabInstructor' | 'LabAttendant';
export type OverrideEffect = 'grant' | 'deny';

export interface PermissionOverride {
  permission: string;
  effect: OverrideEffect;
}

export interface LabStaffMember {
  userId: string;
  email: string;
  fullName: string;
  isActive: boolean;
  role: LabRole | string;
  absentUntil: string | null;
  overrides: PermissionOverride[];
}

export interface StaffUser {
  id: string;
  email: string;
  fullName: string;
  isSuperAdmin: boolean;
  isAdmin?: boolean;
  isActive: boolean;
  departmentRoles: Array<{ departmentId: string; departmentName: string; role: string }>;
  labRoles: Array<{ labId: string; labName: string; role: string }>;
}

export interface StudentRegistryStatus {
  totalStudents: number;
  activeStudents: number;
  inactiveStudents: number;
  lastSyncedAt: string | null;
}

export interface BackupDestinationStatus {
  destination: string;
  lastAttemptOk: boolean;
  lastAttemptSizeBytes: number;
  lastAttemptError: string | null;
  lastAttemptAt: string;
  lastSuccessFileName: string | null;
  lastSuccessSizeBytes: number | null;
  lastSuccessAt: string | null;
}

export interface LabMergeResult {
  sourceLabId: string;
  targetLabId: string;
  relocations: Array<{
    sku: string;
    fromLocationId: string | null;
    toLocationId: string | null;
    qty: number | string;
  }>;
}

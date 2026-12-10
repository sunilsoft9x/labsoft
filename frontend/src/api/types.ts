export type UserKind = 'staff' | 'student';

export type PermissionMode = 'full' | 'fallback' | 'view';

export interface MeLab {
  id: string;
  name: string;
  departmentId: string;
  inchargeAvailable: boolean;
  permissions: Record<string, PermissionMode>;
}

export interface MeResponse {
  id: string;
  kind: UserKind;
  email: string;
  name: string;
  isSuperAdmin: boolean;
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

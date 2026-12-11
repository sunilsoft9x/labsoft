import { apiRequest } from './client';
import { ApiError } from './types';

export type StudentImportMode = 'FullSync' | 'AddUpdateOnly';

export interface RegistryImportAccess {
  canImportStaff: boolean;
  canImportStudents: boolean;
  studentModes: StudentImportMode[];
}

export interface StudentImportRowPreview {
  rollNo: string;
  fullName: string;
  email: string;
  changedFields: string[];
}

export interface StudentImportPlan {
  mode: StudentImportMode;
  rows: number;
  added: number;
  updated: number;
  unchanged: number;
  deactivated: number;
  activeBefore: number;
  needsMassDeactivationApproval: boolean;
  addedSample: StudentImportRowPreview[];
  updatedSample: StudentImportRowPreview[];
  deactivatedSample: StudentImportRowPreview[];
}

export interface StaffImportRowPreview {
  email: string;
  fullName: string;
  labCode: string | null;
  role: string | null;
  change: string;
}

export interface StaffImportPlan {
  rows: number;
  staffAdded: number;
  staffUpdated: number;
  staffUnchanged: number;
  rolesAdded: number;
  rolesUnchanged: number;
  sample: StaffImportRowPreview[];
}

export interface StudentImportInput {
  csv: string;
  mode: StudentImportMode;
  fileName?: string;
  allowMassDeactivation?: boolean;
  expectedDeactivated?: number;
}

export const STUDENT_CSV_TEMPLATE =
  'roll_no,email,full_name,program,batch,semester\n2110990001,first.student@chitkara.edu.in,First Student,BE CSE,2026,3\n';

export const STAFF_CSV_TEMPLATE =
  'email,full_name,lab_code,role\nnew.teacher@chitkara.edu.in,New Teacher,LAB-CODE,LabInstructor\n';

export function getRegistryImportAccess(): Promise<RegistryImportAccess> {
  return apiRequest<RegistryImportAccess>('/admin/imports/access');
}

export function previewStudentImport(input: StudentImportInput): Promise<StudentImportPlan> {
  return apiRequest<StudentImportPlan>('/admin/students/import/preview', { method: 'POST', body: input });
}

export function applyStudentImport(input: StudentImportInput): Promise<StudentImportPlan> {
  return apiRequest<StudentImportPlan>('/admin/students/import', { method: 'POST', body: input });
}

export function previewStaffImport(csv: string, fileName?: string): Promise<StaffImportPlan> {
  return apiRequest<StaffImportPlan>('/admin/staff/import/preview', { method: 'POST', body: { csv, fileName } });
}

export function applyStaffImport(csv: string, fileName?: string): Promise<StaffImportPlan> {
  return apiRequest<StaffImportPlan>('/admin/staff/import', { method: 'POST', body: { csv, fileName } });
}

/** Every problem the server found in the file (it reports all rows, not just the first). */
export function importProblems(error: unknown): { messages: string[]; total: number } | null {
  if (!(error instanceof ApiError) || error.problem?.title !== 'invalid_csv') {
    return null;
  }
  const raw = error.problem.problems;
  const messages = Array.isArray(raw) ? raw.filter((p): p is string => typeof p === 'string') : [error.message];
  const total = typeof error.problem.totalProblems === 'number' ? error.problem.totalProblems : messages.length;
  return { messages, total };
}

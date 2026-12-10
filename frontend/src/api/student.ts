import { apiRequest } from './client';
import { StudentIssue, StudentProfile, StudentProfilePatch } from './types';

export function getStudentProfile(): Promise<StudentProfile> {
  return apiRequest<StudentProfile>('/students/me');
}

export function updateStudentProfile(patch: StudentProfilePatch): Promise<StudentProfile> {
  return apiRequest<StudentProfile>('/students/me', {
    method: 'PATCH',
    body: patch,
  });
}

export function getStudentIssues(status?: 'open' | 'history' | string): Promise<StudentIssue[]> {
  const query = status ? `?status=${encodeURIComponent(status)}` : '';
  return apiRequest<StudentIssue[]>(`/students/me/issues${query}`);
}

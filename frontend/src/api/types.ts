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

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { clearCsrfToken } from '../../api/client';
import { AuthProvider } from '../../auth/AuthContext';
import { AppRoutes } from '../../App';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });
}

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

const inchargeMe = {
  id: 'incharge-1',
  kind: 'staff',
  email: 'seed.incharge@chitkara.edu.in',
  name: 'Seed Lab Incharge',
  isSuperAdmin: false,
  isAdmin: false,
  labs: [
    {
      id: 'lab-1',
      name: 'IoT Lab',
      departmentId: 'dept-1',
      inchargeAvailable: true,
      role: 'LabIncharge',
      permissions: { 'issue.hourly': 'full' },
    },
  ],
};

const adminMe = {
  id: 'admin-1',
  kind: 'staff',
  email: 'registry.admin@chitkara.edu.in',
  name: 'Registry Admin',
  isSuperAdmin: false,
  isAdmin: true,
  labs: [],
};

function plan(overrides: Record<string, unknown> = {}) {
  return {
    mode: 'FullSync',
    rows: 2,
    added: 1,
    updated: 0,
    unchanged: 1,
    deactivated: 300,
    activeBefore: 1000,
    needsMassDeactivationApproval: true,
    addedSample: [{ rollNo: '2110990001', fullName: 'New Student', email: 'new@chitkara.edu.in', changedFields: [] }],
    updatedSample: [],
    deactivatedSample: [],
    ...overrides,
  };
}

function pickFile(contents: string) {
  const input = screen.getByLabelText('CSV file') as HTMLInputElement;
  const file = new File([contents], 'students.csv', { type: 'text/csv' });
  fireEvent.change(input, { target: { files: [file] } });
}

describe('CSV import page', () => {
  beforeEach(() => {
    clearCsrfToken();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('lets a Lab Incharge import students in add/update mode only, with no staff tab', async () => {
    const posts: Array<{ url: string; body: Record<string, unknown> }> = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/me') return jsonResponse(inchargeMe);
        if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
        if (url === '/api/admin/imports/access') {
          return jsonResponse({ canImportStaff: false, canImportStudents: true, studentModes: ['AddUpdateOnly'] });
        }
        if (init?.method === 'POST') {
          posts.push({ url, body: JSON.parse(String(init.body)) });
          return jsonResponse(plan({ mode: 'AddUpdateOnly', deactivated: 0, needsMassDeactivationApproval: false }));
        }
        return jsonResponse({}, 404);
      }),
    );

    renderAt('/imports');
    expect(await screen.findByText('Import students')).toBeDefined();
    expect(screen.queryByRole('tab', { name: 'Staff' })).toBeNull();
    expect(screen.getByText(/never deactivates anyone/)).toBeDefined();

    pickFile('roll_no,email,full_name,program,batch,semester\n2110990001,new@chitkara.edu.in,New Student,BE,2026,1\n');
    const previewButton = screen.getByRole('button', { name: 'Preview import' });
    await waitFor(() => expect((previewButton as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(previewButton);

    expect(await screen.findByText(/Nothing has been changed yet/)).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Apply import' }));
    expect(await screen.findByText(/Import applied: 1 added/)).toBeDefined();

    expect(posts.map((p) => p.url)).toEqual(['/api/admin/students/import/preview', '/api/admin/students/import']);
    expect(posts.every((p) => p.body.mode === 'AddUpdateOnly')).toBe(true);
  });

  it('requires an Admin to allow mass deactivation before a full sync applies', async () => {
    const posts: Array<{ url: string; body: Record<string, unknown> }> = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/me') return jsonResponse(adminMe);
        if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
        if (url === '/api/admin/imports/access') {
          return jsonResponse({ canImportStaff: true, canImportStudents: true, studentModes: ['FullSync', 'AddUpdateOnly'] });
        }
        if (init?.method === 'POST') {
          posts.push({ url, body: JSON.parse(String(init.body)) });
          return jsonResponse(plan());
        }
        return jsonResponse({}, 404);
      }),
    );

    renderAt('/imports');
    expect(await screen.findByRole('tab', { name: 'Staff' })).toBeDefined();
    pickFile('roll_no,email,full_name,program,batch,semester\n');
    const previewButton = screen.getByRole('button', { name: 'Preview import' });
    await waitFor(() => expect((previewButton as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(previewButton);

    expect(await screen.findByText(/would deactivate 300 of 1000 active students/)).toBeDefined();
    const apply = screen.getByRole('button', { name: 'Apply import' }) as HTMLButtonElement;
    expect(apply.disabled).toBe(true);
    fireEvent.click(screen.getByLabelText('Allow mass deactivation'));
    expect(apply.disabled).toBe(false);
    fireEvent.click(apply);

    await waitFor(() => expect(posts).toHaveLength(2));
    expect(posts[1].body).toMatchObject({ mode: 'FullSync', expectedDeactivated: 300, allowMassDeactivation: true });
  });

  it('lists every problem the server found in the file', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/me') return jsonResponse(adminMe);
        if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
        if (url === '/api/admin/imports/access') {
          return jsonResponse({ canImportStaff: true, canImportStudents: true, studentModes: ['FullSync', 'AddUpdateOnly'] });
        }
        if (init?.method === 'POST') {
          return jsonResponse(
            {
              title: 'invalid_csv',
              detail: 'Staff CSV row 2 needs a valid @chitkara.edu.in email. (1 more problem in the file.)',
              problems: ['Staff CSV row 2 needs a valid @chitkara.edu.in email.', 'Row 3: no lab has code \'NOPE\'.'],
              totalProblems: 2,
            },
            400,
          );
        }
        return jsonResponse({}, 404);
      }),
    );

    renderAt('/imports');
    fireEvent.click(await screen.findByRole('tab', { name: 'Staff' }));
    expect(await screen.findByText('Import staff')).toBeDefined();
    pickFile('email,full_name\n');
    const previewButton = screen.getByRole('button', { name: 'Preview import' });
    await waitFor(() => expect((previewButton as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(previewButton);

    expect(await screen.findByText(/The file has 2 problems/)).toBeDefined();
    expect(screen.getByText("Row 3: no lab has code 'NOPE'.")).toBeDefined();
  });
});

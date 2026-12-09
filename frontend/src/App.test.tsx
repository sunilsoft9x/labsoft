import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { AuthProvider } from './auth/AuthContext';
import { clearCsrfToken } from './api/client';
import { AppRoutes } from './App';

function renderAt(initialPath: string) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[initialPath]}>
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('Web app shell and auth routing', () => {
  beforeEach(() => {
    clearCsrfToken();
    localStorage.clear();
    sessionStorage.clear();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('redirects unauthenticated users to /login', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValueOnce(new Response(null, { status: 401 })),
    );

    renderAt('/desk');

    expect(await screen.findByRole('heading', { name: 'Sign in to LabSoft' })).toBeDefined();
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });

  it('renders role-aware navigation for authenticated staff and supports logout', async () => {
    const mePayload = {
      id: 'staff-1',
      kind: 'staff',
      email: 'seed.incharge@chitkara.edu.in',
      name: 'Seed Lab Incharge',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: {
            'issue.hourly': 'full',
            'return.process': 'full',
            'issue.days.approve': 'full',
            'reports.export': 'full',
            'settings.edit': 'full',
          },
        },
      ],
    };

    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(
        new Response(JSON.stringify(mePayload), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ requestToken: 'csrf-token' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/');

    expect(await screen.findByRole('heading', { name: 'Counter Desk' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Approvals' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Reports' })).toBeDefined();
    expect(screen.queryByRole('link', { name: 'My Loans' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Sign out' }));

    await waitFor(() => {
      expect(screen.getByRole('heading', { name: 'Sign in to LabSoft' })).toBeDefined();
    });

    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });
});

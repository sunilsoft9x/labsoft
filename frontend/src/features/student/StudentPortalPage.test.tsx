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
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('StudentPortalPage', () => {
  beforeEach(() => {
    clearCsrfToken();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('renders IST countdowns, holds, history, and updates E.164 phone and notifyPrefs', async () => {
    const mePayload = {
      id: 'stu-1',
      kind: 'student',
      email: 'seed.student1@chitkara.edu.in',
      name: 'Seed Student 1',
      isSuperAdmin: false,
      labs: [],
    };

    const profilePayload = {
      id: 'stu-1',
      rollNo: '0000000001',
      email: 'seed.student1@chitkara.edu.in',
      fullName: 'Seed Student 1',
      program: 'Engineering',
      batch: '2026',
      semester: 1,
      phone: null,
      notifyPrefs: { predue: true, receipts: true },
      activeHolds: [{ labId: null, reason: 0, placedAt: '2026-12-09T10:00:00Z' }],
    };

    const dueInTwoHours = new Date(Date.now() + 2 * 60 * 60 * 1000).toISOString();
    const issuesPayload = [
      {
        id: 'iss-1',
        referenceNumber: 42,
        labId: 'lab-1',
        labName: 'IoT Lab',
        issueType: 'Hourly',
        status: 'Issued',
        purpose: 'Sensor lab',
        requestedAt: null,
        approvedAt: null,
        issuedAt: '2026-12-10T04:00:00Z',
        dueAt: dueInTwoHours,
        closedAt: null,
        lines: [
          {
            id: 'line-1',
            itemId: 'item-1',
            itemSku: 'IOT01-DSO-TBS1102',
            itemName: 'Tektronix 100 MHz DSO',
            unitCode: 'pcs',
            kind: 'Returnable',
            tracking: 'Serialised',
            assetUnitId: 'asset-1',
            assetTag: 'DSO-TEK-0001',
            quantityIssued: 1,
            quantityReturned: 0,
            quantityConsumed: 0,
            quantityIncident: 0,
            lineStatus: 'Open',
          },
        ],
      },
      {
        id: 'iss-2',
        referenceNumber: 12,
        labId: 'lab-1',
        labName: 'IoT Lab',
        issueType: 'Hourly',
        status: 'Closed',
        purpose: null,
        requestedAt: null,
        approvedAt: null,
        issuedAt: '2026-12-08T04:00:00Z',
        dueAt: '2026-12-08T06:00:00Z',
        closedAt: '2026-12-08T05:30:00Z',
        lines: [
          {
            id: 'line-2',
            itemId: 'item-2',
            itemSku: 'IOT01-SOLDER-6040',
            itemName: 'Solder wire 0.8 mm',
            unitCode: 'm',
            kind: 'Consumable',
            tracking: 'Bulk',
            assetUnitId: null,
            assetTag: null,
            quantityIssued: 10,
            quantityReturned: 6,
            quantityConsumed: 4,
            quantityIncident: 0,
            lineStatus: 'Closed',
          },
        ],
      },
    ];

    let patchedBody: Record<string, unknown> | null = null;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/me') return jsonResponse(mePayload);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-stu' });
      if (url === '/api/students/me' && method === 'GET') return jsonResponse(profilePayload);
      if (url === '/api/students/me' && method === 'PATCH') {
        patchedBody = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        return jsonResponse({ ...profilePayload, ...patchedBody });
      }
      if (url === '/api/students/me/issues') return jsonResponse(issuesPayload);
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/student']}>
          <AuthProvider>
            <AppRoutes />
          </AuthProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(await screen.findByText('ISS-000042')).toBeDefined();
    expect(screen.getByText(/Due in 1h|Due in 2h/)).toBeDefined();
    expect(screen.getByText('Overdue')).toBeDefined();
    expect(screen.getByText('ISS-000012')).toBeDefined();
    expect(screen.queryByRole('link', { name: 'Items' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Storage' })).toBeNull();

    const phoneInput = screen.getByLabelText('Phone (E.164 format)');
    fireEvent.change(phoneInput, { target: { value: '12345' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save contact preferences' }));
    expect(
      await screen.findByText('Phone number must use E.164 format, e.g. +919876543210.'),
    ).toBeDefined();
    expect(patchedBody).toBeNull();

    fireEvent.change(phoneInput, { target: { value: '+919876543210' } });
    fireEvent.click(screen.getByLabelText('Pre-due reminder emails'));
    fireEvent.click(screen.getByRole('button', { name: 'Save contact preferences' }));

    await waitFor(() => {
      expect(patchedBody).toEqual({
        phone: '+919876543210',
        notifyPrefs: { predue: false, receipts: true },
      });
    });
    expect(await screen.findByText('Contact details and notification preferences saved.')).toBeDefined();
  });
});

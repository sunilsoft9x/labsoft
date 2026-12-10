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

describe('StoragePage', () => {
  beforeEach(() => {
    clearCsrfToken();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('renders tree hierarchy, shows items in selected box, and creates a child shelf', async () => {
    const mePayload = {
      id: 'staff-1',
      kind: 'staff',
      email: 'seed.incharge@chitkara.edu.in',
      name: 'Seed Incharge',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: { 'items.edit': 'full' },
        },
      ],
    };

    const tree = [
      {
        id: 'alm-1',
        labId: 'lab-1',
        level: 'Almirah',
        parentId: null,
        code: 'ALM01',
        description: 'Main cabinet',
        children: [
          {
            id: 'shf-1',
            labId: 'lab-1',
            level: 'Shelf',
            parentId: 'alm-1',
            code: 'SHF01',
            description: null,
            children: [
              {
                id: 'box-1',
                labId: 'lab-1',
                level: 'Box',
                parentId: 'shf-1',
                code: 'BOX01',
                description: null,
                children: [],
              },
            ],
          },
        ],
      },
    ];

    let createdPayload: Record<string, unknown> | null = null;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/me') return jsonResponse(mePayload);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-123' });
      if (url === '/api/labs/lab-1/locations' && method === 'POST') {
        createdPayload = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        return jsonResponse(
          {
            id: 'shf-2',
            labId: 'lab-1',
            level: 'Shelf',
            parentId: 'alm-1',
            code: 'SHF02',
            description: null,
            children: [],
          },
          201,
        );
      }
      if (url === '/api/labs/lab-1/locations') return jsonResponse(tree);
      if (url.includes('locationId=box-1')) {
        return jsonResponse([
          {
            id: 'item-1',
            labId: 'lab-1',
            sku: 'IOT01-SOLDER-6040',
            name: 'Solder wire 0.8 mm',
            description: null,
            category: 'Consumables',
            kind: 'Consumable',
            tracking: 'Bulk',
            unitCode: 'm',
            locationId: 'box-1',
            totalQty: 500,
            availableQty: 500,
            minThreshold: 0,
            batchNo: null,
            expiryDate: null,
            isActive: true,
          },
        ]);
      }
      if (url.startsWith('/api/labs/lab-1/items')) return jsonResponse([]);
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/storage']}>
          <AuthProvider>
            <AppRoutes />
          </AuthProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(await screen.findByRole('heading', { level: 2, name: 'ALM01 (Almirah)' })).toBeDefined();
    expect(screen.getByText('SHF01')).toBeDefined();
    expect(screen.getByText('BOX01')).toBeDefined();

    fireEvent.click(screen.getByText('BOX01'));
    expect(await screen.findByText('Solder wire 0.8 mm')).toBeDefined();

    fireEvent.click(screen.getAllByText('ALM01')[0]);
    fireEvent.change(screen.getByLabelText('New Shelf code'), { target: { value: 'SHF02' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add Shelf' }));

    await waitFor(() => {
      expect(createdPayload).toEqual({
        level: 'Shelf',
        parentId: 'alm-1',
        code: 'SHF02',
        description: null,
      });
    });
  });
});

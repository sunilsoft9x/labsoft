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

function renderAt(path: string) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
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

describe('ItemsPage', () => {
  beforeEach(() => {
    clearCsrfToken();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('preserves unseen fields like maxQtyPerStudent on edit PUT and renders ledger', async () => {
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
          permissions: { 'items.edit': 'full', 'cost.view': 'full' },
        },
      ],
    };

    const existingItem = {
      id: 'item-1',
      labId: 'lab-1',
      sku: 'IOT01-ESP32-WROOM',
      name: 'ESP32 dev board',
      description: 'WiFi MCU',
      category: 'Embedded',
      kind: 'Returnable',
      tracking: 'Bulk',
      unitCode: 'pcs',
      locationId: 'box-1',
      totalQty: 50,
      availableQty: 50,
      minThreshold: 5,
      averageUnitCost: 350,
      batchNo: null,
      expiryDate: null,
      isActive: true,
      maxQtyPerStudent: 4,
    };

    const locations = [
      {
        id: 'alm-1',
        labId: 'lab-1',
        level: 'Almirah',
        parentId: null,
        code: 'ALM01',
        description: null,
        children: [
          {
            id: 'box-1',
            labId: 'lab-1',
            level: 'Box',
            parentId: 'alm-1',
            code: 'BOX01',
            description: null,
            children: [],
          },
        ],
      },
    ];

    let capturedPutBody: Record<string, unknown> | null = null;

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();

      if (url === '/api/me') return jsonResponse(mePayload);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-123' });
      if (url.startsWith('/api/labs/lab-1/items/item-1/ledger')) {
        return jsonResponse([
          {
            sequence: 1,
            labId: 'lab-1',
            itemId: 'item-1',
            assetUnitId: null,
            assetTag: null,
            action: 'OpeningBalance',
            deltaTotal: 50,
            deltaAvailable: 50,
            totalAfter: 50,
            availableAfter: 50,
            referenceType: 'Seed',
            referenceId: 'ref-1',
            actorId: null,
            actorName: null,
            notes: 'IOT01-ESP32-WROOM',
            createdAt: '2026-12-10T04:00:00Z',
          },
        ]);
      }
      if (url === '/api/labs/lab-1/items/item-1' && method === 'PUT') {
        capturedPutBody = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        return jsonResponse({ ...existingItem, ...capturedPutBody });
      }
      if (url.startsWith('/api/labs/lab-1/items')) return jsonResponse([existingItem]);
      if (url === '/api/labs/lab-1/locations') return jsonResponse(locations);
      if (url === '/api/units') {
        return jsonResponse([
          { code: 'pcs', label: 'pieces', allowsFraction: false },
          { code: 'm', label: 'metres', allowsFraction: true },
        ]);
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    renderAt('/items');

    expect(await screen.findByText('ESP32 dev board')).toBeDefined();
    expect(screen.getByText('Avg Cost (INR)')).toBeDefined();
    expect(screen.getByText('350')).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Edit' }));
    expect(screen.queryByLabelText(/max/i)).toBeNull();

    const nameInput = screen.getByLabelText('Item Name');
    fireEvent.change(nameInput, { target: { value: 'ESP32-S3 dev board' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => {
      expect(capturedPutBody).not.toBeNull();
    });
    expect(capturedPutBody!.name).toBe('ESP32-S3 dev board');
    expect(capturedPutBody!.maxQtyPerStudent).toBe(4);

    fireEvent.click(screen.getByRole('button', { name: 'View ledger' }));
    expect(await screen.findByText('OpeningBalance')).toBeDefined();
    expect(screen.getAllByText('+50.000').length).toBe(2);
  });

  it('hides cost column and edit buttons when caller lacks cost.view and items.edit', async () => {
    const mePayload = {
      id: 'staff-2',
      kind: 'staff',
      email: 'seed.instructor@chitkara.edu.in',
      name: 'Seed Instructor',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: { 'issue.hourly': 'full' },
        },
      ],
    };

    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(mePayload);
      if (url.startsWith('/api/labs/lab-1/items')) {
        return jsonResponse([
          {
            id: 'item-1',
            labId: 'lab-1',
            sku: 'IOT01-RES-10K',
            name: 'Resistor 10k',
            description: null,
            category: 'Electronics',
            kind: 'Consumable',
            tracking: 'Bulk',
            unitCode: 'pcs',
            locationId: null,
            totalQty: 1000,
            availableQty: 1000,
            minThreshold: 0,
            batchNo: null,
            expiryDate: null,
            isActive: true,
          },
        ]);
      }
      if (url === '/api/labs/lab-1/locations') return jsonResponse([]);
      if (url === '/api/units') return jsonResponse([{ code: 'pcs', label: 'pieces', allowsFraction: false }]);
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    renderAt('/items');

    expect(await screen.findByText('Resistor 10k')).toBeDefined();
    expect(screen.queryByText('Avg Cost (INR)')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Add item' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Edit' })).toBeNull();
  });
});

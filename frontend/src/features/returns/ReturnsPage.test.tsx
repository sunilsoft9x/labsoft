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

function renderReturns() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/desk/returns']}>
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

const ME_ATTENDANT = {
  id: 'staff-1',
  kind: 'staff',
  email: 'seed.attendant@chitkara.edu.in',
  name: 'Seed Lab Attendant',
  isSuperAdmin: false,
  labs: [
    {
      id: 'lab-1',
      name: 'IoT Lab',
      departmentId: 'dept-1',
      inchargeAvailable: true,
      permissions: { 'issue.hourly': 'full', 'return.process': 'full' },
    },
  ],
};

const OPEN_ISSUES = [
  {
    id: 'issue-1',
    referenceNumber: 42,
    labId: 'lab-1',
    studentId: 'stu-1',
    studentRollNo: '0000000001',
    studentFullName: 'Seed Student 1',
    studentProgram: 'Engineering',
    studentBatch: '2026',
    issueType: 'Hourly',
    status: 'Issued',
    purpose: 'Lab session',
    issuedAt: '2026-12-10T04:00:00Z',
    dueAt: '2026-12-10T06:00:00Z',
    closedAt: null,
    lines: [
      {
        id: 'line-consumable',
        itemId: 'item-solder',
        itemSku: 'IOT01-SOLDER-6040',
        itemName: 'Solder wire 0.8 mm',
        unitCode: 'm',
        allowsFraction: true,
        kind: 'Consumable',
        tracking: 'Bulk',
        assetUnitId: null,
        assetTag: null,
        quantityIssued: 10,
        quantityReturned: 0,
        quantityConsumed: 0,
        quantityIncident: 0,
        lineStatus: 'Open',
      },
      {
        id: 'line-returnable',
        itemId: 'item-esp32',
        itemSku: 'IOT01-ESP32-WROOM',
        itemName: 'ESP32 dev board',
        unitCode: 'pcs',
        allowsFraction: false,
        kind: 'Returnable',
        tracking: 'Bulk',
        assetUnitId: null,
        assetTag: null,
        quantityIssued: 3,
        quantityReturned: 1,
        quantityConsumed: 0,
        quantityIncident: 0,
        lineStatus: 'Open',
      },
      {
        id: 'line-serial',
        itemId: 'item-dso',
        itemSku: 'IOT01-DSO-TBS1102',
        itemName: 'Tektronix 100 MHz DSO',
        unitCode: 'pcs',
        allowsFraction: false,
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
];

describe('ReturnsPage', () => {
  beforeEach(() => {
    clearCsrfToken();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('settles a consumable with live preview matching the server result', async () => {
    let capturedBody: Record<string, unknown> | null = null;
    let capturedCsrf: string | null = null;
    let capturedIdempotency: string | null = null;
    let settled = false;

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/me') return jsonResponse(ME_ATTENDANT);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-returns' });
      if (url === '/api/labs/lab-1/issues?status=open') {
        if (settled) {
          return jsonResponse([
            {
              ...OPEN_ISSUES[0],
              status: 'PartiallyReturned',
              lines: [
                {
                  ...OPEN_ISSUES[0].lines[0],
                  quantityReturned: 6,
                  quantityConsumed: 4,
                  lineStatus: 'Closed',
                },
                OPEN_ISSUES[0].lines[1],
                OPEN_ISSUES[0].lines[2],
              ],
            },
          ]);
        }
        return jsonResponse(OPEN_ISSUES);
      }
      if (url === '/api/issue-lines/line-consumable/return' && method === 'POST') {
        const headers = new Headers(init?.headers);
        capturedCsrf = headers.get('X-CSRF-TOKEN');
        capturedIdempotency = headers.get('Idempotency-Key');
        capturedBody = JSON.parse(String(init?.body)) as Record<string, unknown>;
        settled = true;
        return jsonResponse({
          id: 'line-consumable',
          issueId: 'issue-1',
          quantityIssued: 10,
          quantityReturned: 6,
          quantityConsumed: 4,
          quantityIncident: 0,
          lineStatus: 1,
          issueStatus: 5,
          totalQty: 496,
          availableQty: 496,
        });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderReturns();

    expect(await screen.findByRole('heading', { name: 'Returns & Settlement' })).toBeDefined();
    expect(await screen.findByText('Solder wire 0.8 mm')).toBeDefined();

    const settleButtons = screen.getAllByRole('button', { name: 'Settle' });
    fireEvent.click(settleButtons[0]);

    const dialog = await screen.findByRole('dialog', {
      name: 'Settle consumable Solder wire 0.8 mm',
    });
    expect(dialog.textContent).toContain('10.000 m');
    expect(dialog.textContent).toContain('Warning: settlement closes this line immediately');

    const input = screen.getByLabelText('Quantity returned now');
    // 0 is allowed for consumables when fully consumed
    fireEvent.change(input, { target: { value: '0' } });
    expect(screen.getByTestId('settlement-preview').textContent).toBe(
      '0.000 m will go back on the shelf, 10.000 m will be recorded as consumed',
    );

    fireEvent.change(input, { target: { value: '6' } });
    expect(screen.getByTestId('settlement-preview').textContent).toBe(
      '6.000 m will go back on the shelf, 4.000 m will be recorded as consumed',
    );

    fireEvent.click(screen.getByRole('button', { name: 'Confirm Settlement' }));

    const status = await screen.findByRole('status');
    expect(status.textContent).toContain('6.000 m returned to shelf');
    expect(status.textContent).toContain('4.000 m recorded as consumed');
    expect(status.textContent).toContain('Line Closed');
    expect(status.textContent).toContain('496.000 / 496.000 m');

    expect(capturedCsrf).toBe('csrf-returns');
    expect(capturedIdempotency).toBeTruthy();
    expect(capturedBody).toEqual({ qtyReturned: 6 });
  });

  it('scans a serialised asset, shows disabled incident button, and returns intact', async () => {
    let returnedAsset = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/me') return jsonResponse(ME_ATTENDANT);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-serial' });
      if (url === '/api/labs/lab-1/issues?status=open') {
        return jsonResponse(returnedAsset ? [] : OPEN_ISSUES);
      }
      if (url === '/api/labs/lab-1/scan/LS1%3AA%3ADSO-TEK-0001') {
        return jsonResponse({
          type: 'asset',
          assetUnit: {
            id: 'asset-1',
            itemId: 'item-dso',
            labId: 'lab-1',
            assetTag: 'DSO-TEK-0001',
            serialNo: 'SN-1',
            status: 'Issued',
            itemSku: 'IOT01-DSO-TBS1102',
            itemName: 'Tektronix 100 MHz DSO',
          },
        });
      }
      if (url === '/api/labs/lab-1/issues?status=open&assetUnitId=asset-1') {
        return jsonResponse(OPEN_ISSUES);
      }
      if (url === '/api/issue-lines/line-serial/return' && method === 'POST') {
        returnedAsset = true;
        return jsonResponse({
          id: 'line-serial',
          issueId: 'issue-1',
          quantityIssued: 1,
          quantityReturned: 1,
          quantityConsumed: 0,
          quantityIncident: 0,
          lineStatus: 1,
          issueStatus: 6,
          totalQty: 20,
          availableQty: 20,
        });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderReturns();

    const scanInput = await screen.findByTestId('returns-scan-input');
    fireEvent.change(scanInput, { target: { value: 'LS1:A:DSO-TEK-0001' } });
    fireEvent.submit(scanInput.closest('form')!);

    const dialog = await screen.findByRole('dialog', {
      name: 'Return serialised asset DSO-TEK-0001',
    });
    expect(dialog.textContent).toContain('Incident reporting arrives in a later update');
    const incidentBtn = screen.getByRole('button', { name: 'Report damage / lost' });
    expect((incidentBtn as HTMLButtonElement).disabled).toBe(true);

    fireEvent.click(screen.getByRole('button', { name: 'Returned intact' }));

    const status = await screen.findByRole('status');
    expect(status.textContent).toContain('Returned Tektronix 100 MHz DSO');
    expect(status.textContent).toContain('1.000 pcs returned to shelf');
    expect(status.textContent).toContain('Issue Closed');
  });

  it('enforces whole numbers for bulk returnables and surfaces 409 conflicts', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/me') return jsonResponse(ME_ATTENDANT);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-ret' });
      if (url === '/api/labs/lab-1/issues?status=open') return jsonResponse(OPEN_ISSUES);
      if (url === '/api/issue-lines/line-returnable/return' && method === 'POST') {
        return jsonResponse(
          { title: 'line_closed', detail: 'Issue line is already settled.' },
          409,
        );
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderReturns();

    expect(await screen.findByText('ESP32 dev board')).toBeDefined();
    const returnButtons = screen.getAllByRole('button', { name: 'Return' });
    fireEvent.click(returnButtons[0]);

    await screen.findByRole('dialog', { name: 'Return ESP32 dev board' });
    const qtyInput = screen.getByLabelText('Quantity returned now');
    expect((qtyInput as HTMLInputElement).value).toBe('2');

    // Fractional value is rejected for returnables
    fireEvent.change(qtyInput, { target: { value: '1.5' } });
    expect(
      screen.getByText('Returnable items accept positive whole numbers only.'),
    ).toBeDefined();
    expect((screen.getByRole('button', { name: 'Confirm Return' }) as HTMLButtonElement).disabled).toBe(
      true,
    );

    fireEvent.change(qtyInput, { target: { value: '2' } });
    expect(screen.getByTestId('return-preview').textContent).toBe(
      '2.000 pcs will go back on the shelf and close the line',
    );
    fireEvent.click(screen.getByRole('button', { name: 'Confirm Return' }));

    await waitFor(() => {
      expect(screen.getByRole('alert').textContent).toContain('Issue line is already settled.');
    });
  });

  it('filters open issues when scanning a student roll number or item SKU', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(ME_ATTENDANT);
      if (url === '/api/labs/lab-1/issues?status=open') return jsonResponse(OPEN_ISSUES);
      if (url === '/api/labs/lab-1/scan/0000000001') {
        return jsonResponse({
          type: 'student',
          student: {
            id: 'stu-1',
            rollNo: '0000000001',
            fullName: 'Seed Student 1',
            program: 'Engineering',
            batch: '2026',
          },
        });
      }
      if (url === '/api/labs/lab-1/issues?status=open&studentId=stu-1') {
        return jsonResponse(OPEN_ISSUES);
      }
      if (url === '/api/labs/lab-1/scan/LS1%3AI%3AIOT01-SOLDER-6040') {
        return jsonResponse({
          type: 'item',
          item: {
            id: 'item-solder',
            labId: 'lab-1',
            sku: 'IOT01-SOLDER-6040',
            name: 'Solder wire 0.8 mm',
            description: null,
            category: 'Consumables',
            kind: 'Consumable',
            tracking: 'Bulk',
            unitCode: 'm',
            locationId: null,
            totalQty: 500,
            availableQty: 490,
            minThreshold: 0,
            batchNo: null,
            expiryDate: null,
            isActive: true,
          },
        });
      }
      if (url === '/api/labs/lab-1/issues?status=open&itemId=item-solder') {
        return jsonResponse(OPEN_ISSUES);
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderReturns();
    const scanInput = await screen.findByTestId('returns-scan-input');

    fireEvent.change(scanInput, { target: { value: '0000000001' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByText('Filter: Seed Student 1 (0000000001)')).toBeDefined();

    fireEvent.change(scanInput, { target: { value: 'LS1:I:IOT01-SOLDER-6040' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByText('Filter: Solder wire 0.8 mm (IOT01-SOLDER-6040)')).toBeDefined();
  });
});
